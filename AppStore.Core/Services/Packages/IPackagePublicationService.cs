using AppStore.Core.Data;

namespace Project.Services.Packages;

public interface IPackagePublicationService
{
    /// <summary>Validates and publishes the selected ZIP with its card; does not replace an existing package.</summary>
    Task PublishAsync(App app, bool isEditMode, string sourceZipPath, string entryExePath,
        CancellationToken cancellationToken = default);

    /// <summary>Replaces the current ZIP only if its metadata matches the version seen in the editor.</summary>
    Task ReplaceAsync(App app, string sourceZipPath, string entryExePath, AppPackage expectedPackage,
        CancellationToken cancellationToken = default);

    /// <summary>Updates an existing published card without changing its package or statistics.</summary>
    Task UpdateMetadataAsync(App app, AppPackage expectedPackage, CancellationToken cancellationToken = default);

    /// <summary>Returns published metadata, or null if the card has no package.</summary>
    AppPackage? GetPackage(Guid appId);
}
