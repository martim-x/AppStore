using AppStore.Core.Data;
using Project.Services.Packages;

namespace Project.Services;

public sealed class StoreLibraryService : IStoreLibraryService
{
    private readonly IStoreLibraryData _data;
    private readonly string _storageRoot;
    private readonly LocalInstallationService _local;
    private readonly StorePackageProbe _packages;
    private readonly PackageInstaller _installer = new();

    public StoreLibraryService(PostgreSQLRepEF repository, string storageRoot)
        : this(repository, storageRoot, new LocalInstallationService()) { }

    internal StoreLibraryService(IStoreLibraryData data, string storageRoot, LocalInstallationService local)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        _data = data;
        _storageRoot = Path.GetFullPath(storageRoot);
        _local = local;
        _packages = data.Sessions.Packages(_storageRoot);
    }

    public async Task<StoreLibrarySnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var session = _data.Sessions.Current;
        var balance = await ReadBalanceAsync(session, cancellationToken).ConfigureAwait(false);
        var rows = await _data.ReadStoreAsync(session.UserId, null, cancellationToken).ConfigureAwait(false);
        var catalog = new List<StoreAppEntry>();
        var library = new List<StoreAppEntry>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _data.Sessions.EnsureCurrent(session);
            var entry = Describe(row, session.UserId, balance.HasValue, cancellationToken);
            if (entry.IsForSale || (balance.HasValue && row.CanManageCatalog))
                catalog.Add(entry);
            if (entry.IsOwned)
                library.Add(entry);
        }
        _data.Sessions.EnsureCurrent(session);
        return new(balance.HasValue ? session.UserId : null, balance, catalog.AsReadOnly(), library.AsReadOnly());
    }

    public async Task<StoreCard?> GetCardAsync(Guid appId, CancellationToken cancellationToken = default)
    {
        var session = _data.Sessions.Current;
        var balance = await ReadBalanceAsync(session, cancellationToken).ConfigureAwait(false);
        var rows = await _data.ReadStoreAsync(session.UserId, appId, cancellationToken).ConfigureAwait(false);
        _data.Sessions.EnsureCurrent(session);
        var row = rows.SingleOrDefault();
        if (row is null)
            return null;
        var entry = Describe(row, session.UserId, balance.HasValue, cancellationToken);
        _data.Sessions.EnsureCurrent(session);
        return new(balance.HasValue ? session.UserId : null, balance, entry, row.UserRating);
    }

    public Task<decimal?> GetBalanceAsync(CancellationToken cancellationToken = default) =>
        ReadBalanceAsync(_data.Sessions.Current, cancellationToken);

    public async Task<StoreInstallResult> InstallAsync(Guid appId, Guid expectedUserId,
        IProgress<PackageInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var (session, app) = await RequireOwnedAsync(appId, expectedUserId, cancellationToken).ConfigureAwait(false);
        // Keep synchronous ZIP inspection, decompression and filesystem work off the UI dispatcher,
        // even when an awaited operation happens to complete synchronously.
        return await Task.Run(() => InstallOwnedAsync(session, app, appId, progress, cancellationToken),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<StoreInstallResult> InstallOwnedAsync(StoreSession session, StoreOwnedApp app, Guid appId,
        IProgress<PackageInstallProgress>? progress, CancellationToken cancellationToken)
    {
        _data.Sessions.EnsureCurrent(session);
        var local = CheckLocal(session.UserId, appId, app.Package);
        if (local.Status != LocalInstallationStatus.NotInstalled)
            return new(StoreInstallStatus.InstallationBlocked, InstallationStatus: local.Status, Error: local.Error);
        var (status, stamp, error) = _packages.Check(app.Package, cancellationToken);
        if (status != StorePackageStatus.Available)
            return new(StoreInstallStatus.PackageUnavailable, PackageStatus: status, Error: error);

        var package = app.Package!;
        // Recheck identity after disk inspection and before handing work to the installer.
        using var installationLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Ended);
        // Acquire the session gate only to dispatch the worker. Never hold it during synchronous ZIP
        // inspection, extraction callbacks, hashing, or other disk work.
        var install = _data.Sessions.Run(session, cancellationToken, () => Task.Run(() =>
            _installer.InstallAsync(_storageRoot, session.UserId, appId, package.EntryExePath,
                package.ZipSizeBytes, package.UnpackedSizeBytes, package.PayloadSha256, progress,
                installationLifetime.Token), installationLifetime.Token));
        try
        {
            return new(StoreInstallStatus.Installed, await install.ConfigureAwait(false));
        }
        catch (PackageValidationException ex)
        {
            if (stamp is { } revision)
                _packages.RememberFailure(appId, revision);
            return new(StoreInstallStatus.PackageUnavailable, PackageStatus: StorePackageStatus.Invalid, Error: ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Includes an unavailable destination, insufficient space, or a ZIP that changed after preflight.
            var afterFailure = _packages.Check(package, cancellationToken);
            return afterFailure.Status == StorePackageStatus.Available
                ? new(StoreInstallStatus.Failed, Error: ex)
                : new(StoreInstallStatus.PackageUnavailable, PackageStatus: afterFailure.Status, Error: ex);
        }
    }

    public async Task<LocalInstallationResult> OpenAsync(Guid appId, Guid expectedUserId,
        CancellationToken cancellationToken = default)
    {
        var (session, app) = await RequireOwnedAsync(appId, expectedUserId, cancellationToken).ConfigureAwait(false);
        return _data.Sessions.Run(session, cancellationToken, () =>
            ReportUnusableEntry(_local.Open(_storageRoot, session.UserId, appId, app.Package?.EntryExePath ?? "")));
    }

    public async Task<bool> RateInstalledAppAsync(Guid appId, int value, Guid expectedUserId,
        CancellationToken cancellationToken = default)
    {
        if (value < RatingAggregator.MinValue || value > RatingAggregator.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(value));

        var (session, app) = await RequireOwnedAsync(appId, expectedUserId, cancellationToken).ConfigureAwait(false);
        return _data.Sessions.Run(session, cancellationToken, () =>
        {
            if (CheckLocal(session.UserId, appId, app.Package).Status != LocalInstallationStatus.Ready)
                return false;

            _data.SaveRating(session, appId, value);
            return true;
        });
    }

    public async Task<StoreRemovalPreparation?> PrepareRemovalAsync(Guid appId, Guid expectedUserId,
        CancellationToken cancellationToken = default)
    {
        var (session, app) = await RequireOwnedAsync(appId, expectedUserId, cancellationToken).ConfigureAwait(false);
        return _data.Sessions.Run(session, cancellationToken, () => PrepareRemoval(session, appId, app.Package, cancellationToken));
    }

    private StoreRemovalPreparation? PrepareRemoval(StoreSession session, Guid appId, AppPackage? package, CancellationToken ct)
    {
        var local = CheckLocal(session.UserId, appId, package).Status;
        if (local is not (LocalInstallationStatus.Ready or LocalInstallationStatus.MissingExecutable)) return null;
        var identity = _local.GetRemovalIdentity(_storageRoot, session.UserId, appId);
        if (identity is null) return null;
        var probe = _packages.Check(package, ct);
        return new(session, appId, probe.Status, probe.Stamp, identity, local);
    }

    public async Task<StoreRemovalResult> ConfirmRemovalAsync(StoreRemovalPreparation preparation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preparation);
        _data.Sessions.EnsureCurrent(preparation.Session);
        var (session, app) = await RequireOwnedAsync(preparation.AppId, preparation.Session.UserId, cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(session, preparation.Session)) throw new UnauthorizedAccessException("The removal session changed.");
        return _data.Sessions.Run(session, cancellationToken, () =>
        {
            var fresh = PrepareRemoval(session, preparation.AppId, app.Package, cancellationToken);
            if (fresh is null || fresh.Identity != preparation.Identity || fresh.LocalStatus != preparation.LocalStatus)
                return new StoreRemovalResult(new(LocalInstallationStatus.InstallationUnavailable));
            if (fresh.PackageStatus != preparation.PackageStatus || fresh.PackageStamp != preparation.PackageStamp)
                return new StoreRemovalResult(null, fresh);
            // A valid available ZIP is held open during removal. On Windows FileShare.Read
            // denies concurrent writes and deletion; recheck while holding the same path.
            FileStream? hold = null;
            try
            {
                if (!fresh.RequiresWarning)
                {
                    try { hold = PackageArchiveService.OpenRead(Path.Combine(_storageRoot, "Packages", $"{preparation.AppId:D}.zip")); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        var changed = PrepareRemoval(session, preparation.AppId, app.Package, cancellationToken);
                        return changed is not null && changed.Identity == preparation.Identity && changed.LocalStatus == preparation.LocalStatus && changed.RequiresWarning
                            ? new StoreRemovalResult(null, changed)
                            : new StoreRemovalResult(new(LocalInstallationStatus.InstallationUnavailable));
                    }
                    var locked = PrepareRemoval(session, preparation.AppId, app.Package, cancellationToken);
                    if (locked is null || locked.Identity != preparation.Identity || locked.LocalStatus != preparation.LocalStatus)
                        return new StoreRemovalResult(new(LocalInstallationStatus.InstallationUnavailable));
                    if (locked.PackageStatus != fresh.PackageStatus || locked.PackageStamp != fresh.PackageStamp)
                        return new StoreRemovalResult(null, locked);
                }
                return new StoreRemovalResult(_local.RemoveConfirmed(_storageRoot, session.UserId, preparation.AppId, preparation.Identity));
            }
            finally { hold?.Dispose(); }
        });
    }

    private async Task<decimal?> ReadBalanceAsync(StoreSession session, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var balance = session.UserId == Guid.Empty ? null : await _data.ReadBalanceAsync(session.UserId, ct).ConfigureAwait(false);
        _data.Sessions.EnsureCurrent(session);
        return balance;
    }

    private StoreAppEntry Describe(StoreRow row, Guid userId, bool authenticated, CancellationToken ct)
    {
        var packageStatus = _packages.Check(row.Package, ct).Status;
        var isOwned = authenticated && row.IsOwned;
        var localStatus = isOwned ? CheckLocal(userId, row.App.Id, row.Package).Status : (LocalInstallationStatus?)null;
        return new(row.App, isOwned, packageStatus, localStatus,
            CanBuy: authenticated && !isOwned && row.App.IsInStock && packageStatus == StorePackageStatus.Available,
            CanReinstallFromPackage: isOwned && packageStatus == StorePackageStatus.Available);
    }

    private LocalInstallationResult CheckLocal(Guid userId, Guid appId, AppPackage? package) =>
        ReportUnusableEntry(_local.Check(_storageRoot, userId, appId, package?.EntryExePath ?? ""));

    // Registration without a usable entry path must not make an existing folder look absent.
    private static LocalInstallationResult ReportUnusableEntry(LocalInstallationResult result) =>
        result.Error is PackageValidationException { Error: PackageValidationError.UnsafePath }
            ? new(LocalInstallationStatus.MissingExecutable, result.Error) : result;

    private async Task<(StoreSession Session, StoreOwnedApp App)> RequireOwnedAsync(Guid appId, Guid expectedUserId,
        CancellationToken ct)
    {
        var session = RequireSession(expectedUserId, ct);
        var app = await _data.ReadOwnedAsync(session.UserId, appId, ct).ConfigureAwait(false);
        _data.Sessions.EnsureCurrent(session);
        return (session, app ?? throw new UnauthorizedAccessException("The current account does not own this app."));
    }

    private StoreSession RequireSession(Guid expectedUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var session = _data.Sessions.Current;
        if (session.UserId == Guid.Empty || session.UserId != expectedUserId)
            throw new UnauthorizedAccessException("The action does not belong to the current account.");
        return session;
    }

}
