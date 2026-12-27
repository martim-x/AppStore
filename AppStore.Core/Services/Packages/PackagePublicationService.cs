using AppStore.Core.Data;

namespace Project.Services.Packages;

/// <summary>Publishes or explicitly replaces the portable ZIP for a catalog card.</summary>
public sealed class PackagePublicationService(PostgreSQLRepEF repository, string storageRoot) : IPackagePublicationService
{
    private readonly string _packagesRoot = Path.Combine(Path.GetFullPath(storageRoot), "Packages");
    private readonly PackageArchiveService _archive = new();

    public Task PublishAsync(App app, bool isEditMode, string sourceZipPath, string entryExePath,
        CancellationToken cancellationToken = default) =>
        PublishCoreAsync(app, isEditMode, sourceZipPath, entryExePath, null, cancellationToken);

    public Task ReplaceAsync(App app, string sourceZipPath, string entryExePath, AppPackage expectedPackage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(expectedPackage);
        if (app.Id != expectedPackage.AppId)
            throw new ArgumentException("Expected package belongs to a different catalog card.");
        return PublishCoreAsync(app, true, sourceZipPath, entryExePath, expectedPackage, cancellationToken);
    }

    private async Task PublishCoreAsync(App app, bool isEditMode, string sourceZipPath, string entryExePath,
        AppPackage? expectedPackage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Id == Guid.Empty)
            throw new ArgumentException("The catalog card must have an ID.", nameof(app));

        var session = await repository.GetPublicationAdminAsync(cancellationToken).ConfigureAwait(false);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Ended);
        var ct = lifetime.Token;
        var appId = app.Id;
        Directory.CreateDirectory(_packagesRoot);
        PackageArchiveService.EnsureNotLink(File.GetAttributes(_packagesRoot), _packagesRoot);
        using var file = new PublicationFile(_packagesRoot, appId);
        await file.StageAsync(sourceZipPath, ct).ConfigureAwait(false);
        var archive = await _archive.CheckZipAsync(file.StagingPath, ct).ConfigureAwait(false);
        var selected = string.IsNullOrEmpty(entryExePath) ? archive.EntryExePath : entryExePath;
        if (selected is null || !archive.ExecutablePaths.Contains(selected, StringComparer.Ordinal))
            throw new PackageValidationException(PackageValidationError.MissingExecutable,
                "Select an executable by its relative path from the ZIP candidates.");

        var package = new AppPackage
        {
            AppId = appId,
            ZipSizeBytes = archive.ZipSizeBytes,
            UnpackedSizeBytes = archive.UnpackedSizeBytes,
            EntryExePath = selected,
            PayloadSha256 = archive.PayloadSha256
        };
        var sizeMB = package.ZipSizeBytes / (1024d * 1024d);
        await repository.PublishPackageAsync(session, app, isEditMode, package, sizeMB, file, ct, expectedPackage)
            .ConfigureAwait(false);
        app.SizeMB = sizeMB;
    }

    public Task UpdateMetadataAsync(App app, AppPackage expectedPackage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(expectedPackage);
        if (app.Id != expectedPackage.AppId)
            throw new ArgumentException("Expected package belongs to a different catalog card.");
        return repository.UpdatePublishedCardAsync(app, expectedPackage, cancellationToken);
    }

    /// <summary>Reads stored metadata; does not check whether the ZIP is currently available.</summary>
    public AppPackage? GetPackage(Guid appId) => repository.GetPublishedPackage(appId);
}

/// <summary>One operation's file state. The repository coordinates promotion and rollback under its DB lock.</summary>
internal sealed class PublicationFile(string packagesRoot, Guid appId) : IDisposable
{
    private readonly string _finalPath = Path.Combine(packagesRoot, $"{appId:D}.zip");
    private readonly string _backupPath = Path.Combine(packagesRoot, $".previous-{Guid.NewGuid():N}.tmp");
    private bool _ownsStagingFile;
    private bool _hasBackup;
    private FileStream? _promotedLease;
    public string StagingPath { get; } = Path.Combine(packagesRoot, $".publication-{Guid.NewGuid():N}.tmp");
    public bool IsPromoted { get; private set; }

    public async Task StageAsync(string sourceZipPath, CancellationToken cancellationToken)
    {
        using var source = PackageArchiveService.OpenRead(sourceZipPath);
        await using var target = new FileStream(StagingPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 64 * 1024, FileOptions.Asynchronous);
        _ownsStagingFile = true;
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        target.Flush(flushToDisk: true);
    }

    public void Promote(bool replaceExisting = false)
    {
        if (IsPromoted)
            return;

        // Explicit replacement keeps the old archive until the database commit is confirmed.
        // Ordinary first publication still never overwrites an existing file.
        if (replaceExisting && File.Exists(_finalPath))
        {
            PackageArchiveService.EnsureNotLink(File.GetAttributes(_finalPath), _finalPath);
            File.Replace(StagingPath, _finalPath, _backupPath);
            _hasBackup = true;
        }
        else
            File.Move(StagingPath, _finalPath, overwrite: false);
        _ownsStagingFile = false;
        IsPromoted = true;
    }

    // On Windows this denies ordinary writes/deletion through commit and any reconciliation.
    public void KeepPromotedOpen() => _promotedLease ??= PackageArchiveService.OpenRead(_finalPath);

    public void DeletePromoted()
    {
        if (IsPromoted)
        {
            _promotedLease?.Dispose();
            _promotedLease = null;
            if (_hasBackup)
            {
                File.Replace(_backupPath, _finalPath, null);
                _hasBackup = false;
            }
            else
                File.Delete(_finalPath);
            IsPromoted = false;
        }
    }

    public void ConfirmCommitted()
    {
        if (!_hasBackup) return;
        try
        {
            File.Delete(_backupPath);
            _hasBackup = false;
        }
        catch (IOException ex) { System.Diagnostics.Trace.TraceWarning("Package backup cleanup failed: {0}", ex.Message); }
        catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.TraceWarning("Package backup cleanup failed: {0}", ex.Message); }
    }

    public void Dispose()
    {
        _promotedLease?.Dispose();
        if (_ownsStagingFile)
            File.Delete(StagingPath);
    }
}
