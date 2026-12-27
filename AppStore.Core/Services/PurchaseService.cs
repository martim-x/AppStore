using AppStore.Core.Data;
using Project.Services.Packages;

namespace Project.Services;

/// <summary>Purchases for the authenticated session on the same EF repository as AuthService.</summary>
public sealed class PurchaseService(PostgreSQLRepEF repository, string storageRoot) : IPurchaseService
{
    private readonly string _packagesRoot = Path.Combine(Path.GetFullPath(storageRoot), "Packages");
    private readonly StorePackageProbe _probe = ((IStoreLibraryData)repository).Sessions.Packages(storageRoot);

    public Task<PurchaseResult> PurchaseAsync(Guid appId, decimal confirmedPrice, CancellationToken cancellationToken = default)
        => repository.PurchaseAsync(appId, confirmedPrice, CheckPackage, cancellationToken);

    public Task<PurchaseResult> PurchaseAsync(Guid appId, decimal confirmedPrice, Guid expectedUserId,
        CancellationToken cancellationToken = default)
        => repository.PurchaseAsync(appId, confirmedPrice, CheckPackage, cancellationToken, expectedUserId);

    private (PurchaseStatus? Failure, IDisposable? Lease) CheckPackage(AppPackage package,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(_packagesRoot, $"{package.AppId:D}.zip");
        try
        {
            // Keep a read handle through commit to prevent ordinary writes/deletion on Windows.
            var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var keep = false;
            try
            {
                var status = _probe.Check(package, cancellationToken).Status;
                if (status != StorePackageStatus.Available)
                    return (status switch
                    {
                        StorePackageStatus.Missing => PurchaseStatus.PackageMissing,
                        StorePackageStatus.Inaccessible => PurchaseStatus.PackageInaccessible,
                        _ => PurchaseStatus.PackageInvalid
                    }, null);
                keep = true;
                return (null, lease);
            }
            finally
            {
                if (!keep) lease.Dispose();
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (PurchaseStatus.PackageMissing, null);
        }
        catch (PackageValidationException)
        {
            return (PurchaseStatus.PackageInvalid, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (PurchaseStatus.PackageInaccessible, null);
        }
    }
}
