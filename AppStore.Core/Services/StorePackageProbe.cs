using System.Collections.Concurrent;
using AppStore.Core.Data;
using Project.Services.Packages;

namespace Project.Services;

/// <summary>Reads ZIP headers and declared sizes, not compressed payloads or hashes.</summary>
internal sealed class StorePackageProbe(string storageRoot)
{
    private readonly string _packagesRoot = Path.Combine(storageRoot, "Packages");
    private readonly PackageArchiveLimits _limits = new();
    // Remember full validation failures only for the same publication and on-disk revision.
    private readonly ConcurrentDictionary<Guid, Stamp> _knownBad = new();

    internal readonly record struct Stamp(long Length, DateTime WriteTimeUtc, DateTime CreationTimeUtc,
        long UnpackedSize, string EntryExe, string PayloadSha256);

    internal (StorePackageStatus Status, Stamp? Stamp, Exception? Error) Check(AppPackage? package, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (package is null)
            return (StorePackageStatus.NotPublished, null, null);

        var path = Path.Combine(_packagesRoot, $"{package.AppId:D}.zip");
        try
        {
            // Match installer safety: don't inspect through a reparse point or a device.
            var parents = new Stack<string>();
            for (DirectoryInfo? dir = new(_packagesRoot); dir is not null; dir = dir.Parent)
                parents.Push(dir.FullName);
            while (parents.TryPop(out var dir))
                RequirePath(dir, directory: true);
            RequirePath(path, directory: false);
            using var stream = PackageArchiveService.OpenRead(path);
            if (stream.Length != package.ZipSizeBytes || package.UnpackedSizeBytes <= 0 ||
                package.UnpackedSizeBytes > _limits.MaxUnpackedBytes || package.PayloadSha256 is not { Length: 64 } ||
                !package.PayloadSha256.All(char.IsAsciiHexDigit) || string.IsNullOrEmpty(package.EntryExePath))
                return (StorePackageStatus.Invalid, null, null);

            var stamp = new Stamp(stream.Length, File.GetLastWriteTimeUtc(path), File.GetCreationTimeUtc(path),
                package.UnpackedSizeBytes, package.EntryExePath, package.PayloadSha256);
            if (_knownBad.TryGetValue(package.AppId, out var badStamp) && badStamp == stamp)
                return (StorePackageStatus.Invalid, null, null);

            var selected = PackagePaths.Normalize(package.EntryExePath, directory: false);
            var entries = PortableZipDirectory.Read(stream, _limits.MaxEntries, ct);
            var size = 0L;
            var found = false;
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                if (entry.IsDirectory && entry.Size != 0)
                    return (StorePackageStatus.Invalid, null, null);
                size += entry.Size;
                if (!entry.IsDirectory && string.Equals(entry.Path, selected, StringComparison.Ordinal))
                    found = true;
            }
            return size == package.UnpackedSizeBytes && found && selected.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? (StorePackageStatus.Available, stamp, null)
                : (StorePackageStatus.Invalid, null, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (StorePackageStatus.Missing, null, ex);
        }
        catch (PackageValidationException ex)
        {
            return (StorePackageStatus.Invalid, null, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (StorePackageStatus.Inaccessible, null, ex);
        }
    }

    internal void RememberFailure(Guid appId, Stamp stamp) => _knownBad[appId] = stamp;

    private static void RequirePath(string path, bool directory)
    {
        var attributes = File.GetAttributes(path);
        PackageArchiveService.EnsureNotLink(attributes, path);
        if (attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new IOException($"Unexpected package path type: '{path}'.");
    }
}
