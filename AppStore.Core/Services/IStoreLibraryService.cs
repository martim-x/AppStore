using AppStore.Core.Data;
using Project.Services.Packages;

namespace Project.Services;

public enum StorePackageStatus
{
    NotPublished,
    Missing,
    Inaccessible,
    Invalid,
    Available
}

public sealed record StoreAppEntry(App App, bool IsOwned, StorePackageStatus PackageStatus,
    LocalInstallationStatus? InstallationStatus, bool CanBuy, bool CanReinstallFromPackage)
{
    public bool IsForSale => App.IsInStock;
    public bool CanInstall => CanReinstallFromPackage && InstallationStatus == LocalInstallationStatus.NotInstalled;
    public bool CanOpen => IsOwned && InstallationStatus == LocalInstallationStatus.Ready;
    public bool CanRemove => IsOwned && InstallationStatus is LocalInstallationStatus.Ready or LocalInstallationStatus.MissingExecutable;
}

public sealed record StoreLibrarySnapshot(Guid? UserId, decimal? Balance,
    IReadOnlyList<StoreAppEntry> Catalog, IReadOnlyList<StoreAppEntry> Library)
{
    public bool InstallationStorageUnavailable => Library.Any(e => e.InstallationStatus == LocalInstallationStatus.StorageUnavailable);
}

public sealed record StoreCard(Guid? UserId, decimal? Balance, StoreAppEntry Entry, int? UserRating);

public sealed class StoreRemovalPreparation
{
    internal StoreRemovalPreparation(StoreSession session, Guid appId, StorePackageStatus packageStatus,
        StorePackageProbe.Stamp? packageStamp, LocalInstallationService.RemovalIdentity identity, LocalInstallationStatus localStatus)
    { Session = session; AppId = appId; PackageStatus = packageStatus; PackageStamp = packageStamp; Identity = identity; LocalStatus = localStatus; }
    internal StoreSession Session { get; }
    internal Guid AppId { get; }
    internal StorePackageProbe.Stamp? PackageStamp { get; }
    internal LocalInstallationService.RemovalIdentity Identity { get; }
    internal LocalInstallationStatus LocalStatus { get; }
    public StorePackageStatus PackageStatus { get; }
    public bool RequiresWarning => PackageStatus != StorePackageStatus.Available;
}

public sealed record StoreRemovalResult(LocalInstallationResult? Result, StoreRemovalPreparation? NewConfirmation = null);

public enum StoreInstallStatus { Installed, InstallationBlocked, PackageUnavailable, Failed }

public sealed record StoreInstallResult(StoreInstallStatus Status, string? InstallationPath = null,
    LocalInstallationStatus? InstallationStatus = null, StorePackageStatus? PackageStatus = null, Exception? Error = null);

/// <summary>On-demand snapshots and local actions for the repository's authenticated session.</summary>
/// <remarks>
/// Pass the user ID from the rendered snapshot/card to actions. An unauthenticated, changed or
/// unauthorized session is rejected with UnauthorizedAccessException. InstallationStatus is null
/// for unowned apps; don't infer ownership or installation from the legacy App.IsDownloaded field.
/// </remarks>
public interface IStoreLibraryService
{
    /// <summary>Published apps for shopping and all purchases for the library, including withdrawals.</summary>
    Task<StoreLibrarySnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);
    /// <summary>Fresh card (including a withdrawn card already on screen), or null if no longer in the database.</summary>
    Task<StoreCard?> GetCardAsync(Guid appId, CancellationToken cancellationToken = default);
    Task<decimal?> GetBalanceAsync(CancellationToken cancellationToken = default);
    /// <summary>Installs in a fresh folder. Cancellation or ending the active session cancels extraction.</summary>
    Task<StoreInstallResult> InstallAsync(Guid appId, Guid expectedUserId,
        IProgress<PackageInstallProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<LocalInstallationResult> OpenAsync(Guid appId, Guid expectedUserId, CancellationToken cancellationToken = default);
    /// <summary>Only the current owner with a ready local installation may submit a rating.</summary>
    Task<bool> RateInstalledAppAsync(Guid appId, int value, Guid expectedUserId, CancellationToken cancellationToken = default);
    /// <summary>Capture the exact session, installation and package revision before showing the dialog.</summary>
    Task<StoreRemovalPreparation?> PrepareRemovalAsync(Guid appId, Guid expectedUserId, CancellationToken cancellationToken = default);
    /// <summary>Execute only against the captured state. A changed package requires fresh confirmation.</summary>
    Task<StoreRemovalResult> ConfirmRemovalAsync(StoreRemovalPreparation preparation, CancellationToken cancellationToken = default);
}
