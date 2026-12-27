namespace Project.Services.Packages;

/// <summary>Read-only checks for plain, single-volume ZIP32 portable packages; does not extract or execute them.</summary>
public sealed class PackageArchiveService
{
    private readonly PackageArchiveLimits _limits;

    public PackageArchiveService(PackageArchiveLimits? limits = null)
    {
        _limits = limits ?? new PackageArchiveLimits();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_limits.MaxEntries, nameof(PackageArchiveLimits.MaxEntries));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_limits.MaxUnpackedBytes, nameof(PackageArchiveLimits.MaxUnpackedBytes));
    }

    /// <summary>
    /// Validates stored/deflated ZIP entries and strict UTF-8 paths, and returns metadata for publication.
    /// Executable candidates are names ending in .exe, not PE or portability checks.
    /// </summary>
    public async Task<PackageArchiveResult> CheckZipAsync(string zipPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var zip = OpenRead(zipPath);
        var entries = PortableZipDirectory.Read(zip, _limits.MaxEntries, cancellationToken);
        Array.Sort(entries, (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        var files = entries.Count(entry => !entry.IsDirectory);
        using var payload = new PackagePayloadHash(files, _limits.MaxUnpackedBytes);
        var executables = new List<string>();
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await payload.AppendZipEntryAsync(zip, entry, cancellationToken).ConfigureAwait(false);
            if (!entry.IsDirectory && entry.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                executables.Add(entry.Path);
        }

        cancellationToken.ThrowIfCancellationRequested();
        EnsureNonEmpty(payload.BytesRead);
        if (executables.Count == 0)
            throw new PackageValidationException(PackageValidationError.MissingExecutable, "ZIP has no .exe file.");
        return new PackageArchiveResult(zip.Length, payload.BytesRead, executables.ToArray(), payload.GetHash());
    }

    /// <summary>
    /// Recomputes the same fingerprint on a private, stable staging folder before install completion.
    /// Does not follow reparse points. The caller must exclusively control the root, its ancestors and contents.
    /// Counts regular files against MaxEntries; explicit ZIP directory records do not affect the fingerprint.
    /// </summary>
    public async Task<string> ComputeDirectorySha256Async(string directoryPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = new DirectoryInfo(directoryPath);
        var rootAttributes = File.GetAttributes(root.FullName);
        EnsureNotLink(rootAttributes, root.FullName);
        if ((rootAttributes & FileAttributes.Directory) == 0)
            throw new IOException($"Payload root is not a directory: '{root.FullName}'.");

        var paths = new PackagePaths.Index();
        var files = new List<(string Path, string FullName)>();
        Collect(root, "");
        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        using var payload = new PackagePayloadHash(files.Count, _limits.MaxUnpackedBytes);
        foreach (var (path, fullName) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNotLink(File.GetAttributes(fullName), fullName);
            using var file = OpenRead(fullName);
            await payload.AppendAsync(file, path, file.Length, cancellationToken).ConfigureAwait(false);
        }
        cancellationToken.ThrowIfCancellationRequested();
        EnsureNonEmpty(payload.BytesRead);
        return payload.GetHash();

        void Collect(DirectoryInfo directory, string parent)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = entry.Attributes;
                EnsureNotLink(attributes, entry.FullName);
                var path = PackagePaths.Append(parent, entry.Name);
                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                paths.Add(path, isDirectory);
                if (isDirectory)
                {
                    Collect(new DirectoryInfo(entry.FullName), path);
                }
                else
                {
                    if (files.Count == _limits.MaxEntries)
                        throw new PackageValidationException(PackageValidationError.EntryLimit, "Payload file limit exceeded.");
                    files.Add((path, entry.FullName));
                }
            }
        }
    }

    internal static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.Read, bufferSize: 64 * 1024, FileOptions.Asynchronous);

    private static void EnsureNonEmpty(long bytes)
    {
        if (bytes == 0)
            throw new PackageValidationException(PackageValidationError.EmptyPayload, "Package contents are empty.");
    }

    internal static void EnsureNotLink(FileAttributes attributes, string path)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
            throw new PackageValidationException(PackageValidationError.UnsupportedEntry, $"Link or device in payload path: '{path}'.");
    }
}
