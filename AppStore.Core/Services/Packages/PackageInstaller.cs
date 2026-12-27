namespace Project.Services.Packages;

/// <summary>Bytes extracted so far. Reaching the total does not imply verification or installation succeeded.</summary>
public readonly record struct PackageInstallProgress(long UnpackedBytes, long TotalUnpackedBytes);

/// <summary>Installs published portable packages. The caller checks the user's entitlement.</summary>
public sealed class PackageInstaller
{
    private readonly PackageArchiveLimits _limits;
    private readonly PackageArchiveService _archive;

    public PackageInstaller(PackageArchiveLimits? limits = null)
    {
        _limits = limits ?? new PackageArchiveLimits();
        _archive = new PackageArchiveService(_limits);
    }

    /// <summary>
    /// Installs into an absent Users/{userId}/Apps/{appId} directory and returns its full path.
    /// The caller must keep the storage tree and its ancestors protected against untrusted concurrent edits.
    /// </summary>
    public async Task<string> InstallAsync(string storageRoot, Guid userId, Guid appId, string entryExePath,
        long zipSizeBytes, long unpackedSizeBytes, string payloadSha256,
        IProgress<PackageInstallProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        ArgumentNullException.ThrowIfNull(entryExePath);
        ArgumentNullException.ThrowIfNull(payloadSha256);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zipSizeBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unpackedSizeBytes);
        if (userId == Guid.Empty || appId == Guid.Empty)
            throw new ArgumentException("Installation requires nonempty user and app IDs.");
        if (payloadSha256.Length != 64 || !payloadSha256.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Expected a 64-digit hexadecimal SHA-256 fingerprint.", nameof(payloadSha256));
        if (unpackedSizeBytes > _limits.MaxUnpackedBytes)
            throw new PackageValidationException(PackageValidationError.SizeLimit, "Published package exceeds the unpacked byte limit.");

        var selectedExe = PackagePaths.Normalize(entryExePath, directory: false);
        var root = Path.GetFullPath(storageRoot);
        var appName = appId.ToString("D");
        var zipPath = Path.Combine(root, "Packages", $"{appName}.zip");
        var appsPath = Path.Combine(root, "Users", userId.ToString("D"), "Apps");
        var destination = Path.Combine(appsPath, appName);

        using var zip = OpenPackage(zipPath);
        if (zip.Length != zipSizeBytes)
            throw new PackageValidationException(PackageValidationError.SizeMismatch, "ZIP byte count differs from the published size.");
        var entries = PortableZipDirectory.Read(zip, _limits.MaxEntries, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CheckFreeSpace(appsPath, unpackedSizeBytes);
        EnsureDirectoryPath(appsPath, create: true);
        EnsureAbsent(destination);
        var staging = Path.Combine(appsPath, $".install-{Guid.NewGuid():N}");
        EnsureAbsent(staging);
        Directory.CreateDirectory(staging);
        var committed = false;
        try
        {
            await ExtractAsync(zip, entries, staging, unpackedSizeBytes, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            EnsureDirectoryPath(staging);
            var actualHash = await _archive.ComputeDirectorySha256Async(staging, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, payloadSha256, StringComparison.OrdinalIgnoreCase))
                throw new PackageValidationException(PackageValidationError.PayloadHashMismatch, "Installed payload differs from the published fingerprint.");

            VerifyExecutable(staging, selectedExe);
            EnsureDirectoryPath(staging);
            // Commit the selected entry with the verified files, never as part of the ZIP payload.
            using (var marker = new FileStream(Path.Combine(staging, PackagePaths.InstalledEntry), FileMode.CreateNew, FileAccess.Write))
                marker.Write(PackagePaths.Utf8.GetBytes(selectedExe));
            EnsureAbsent(destination);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            committed = true;
            return destination;
        }
        finally
        {
            if (!committed)
            {
                // Refuse to traverse an ancestor link or to delete a substituted staging root.
                EnsureDirectoryPath(appsPath);
                if (TryGetAttributes(staging) is { } attributes)
                {
                    PackageArchiveService.EnsureNotLink(attributes, staging);
                    RemoveStagingDirectory(staging);
                }
            }
        }
    }

    private static FileStream OpenPackage(string zipPath)
    {
        try
        {
            EnsureDirectoryPath(Path.GetDirectoryName(zipPath)!);
            var attributes = File.GetAttributes(zipPath);
            PackageArchiveService.EnsureNotLink(attributes, zipPath);
            if ((attributes & FileAttributes.Directory) != 0)
                throw new IOException($"Expected a ZIP file at '{zipPath}'.");
            return PackageArchiveService.OpenRead(zipPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("Published ZIP not found.", zipPath, ex);
        }
    }

    private static async Task ExtractAsync(Stream zip, PortableZipDirectory.Entry[] entries, string staging,
        long expectedBytes, IProgress<PackageInstallProgress>? progress, CancellationToken token)
    {
        long written = 0;
        var buffer = new byte[PackageEntryData.BufferSize];
        progress?.Report(new PackageInstallProgress(0, expectedBytes));
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var path = InStaging(staging, entry.Path);
            EnsureDirectoryPath(entry.IsDirectory ? path : Path.GetDirectoryName(path)!, create: true);
            using var output = entry.IsDirectory ? null : new FileStream(path, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, PackageEntryData.BufferSize, FileOptions.Asynchronous);
            await PackageEntryData.ReadZipAsync(zip, entry, buffer, expectedBytes - written,
                async (bytes, ct) =>
                {
                    // The shared reader rejects nonempty directory records before calling the sink.
                    await output!.WriteAsync(bytes, ct).ConfigureAwait(false);
                    written += bytes.Length;
                    progress?.Report(new PackageInstallProgress(written, expectedBytes));
                }, token).ConfigureAwait(false);
        }
        if (written != expectedBytes)
            throw new PackageValidationException(PackageValidationError.SizeMismatch, "Extracted byte count differs from the published size.");
    }

    private static void VerifyExecutable(string staging, string relativePath)
    {
        var path = InStaging(staging, relativePath);
        if (relativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                EnsureDirectoryPath(Path.GetDirectoryName(path)!);
                if (TryGetAttributes(path) is { } attributes)
                {
                    PackageArchiveService.EnsureNotLink(attributes, path);
                    if ((attributes & FileAttributes.Directory) == 0)
                        return;
                }
            }
            catch (DirectoryNotFoundException)
            {
                // A missing component also means the selected executable is not present.
            }
        }
        throw new PackageValidationException(PackageValidationError.MissingExecutable, $"Selected executable not found: '{relativePath}'.");
    }

    private static string InStaging(string staging, string relativePath) =>
        Path.Combine(staging, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static void EnsureDirectoryPath(string path, bool create = false)
    {
        var directories = new Stack<string>();
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
            directories.Push(directory.FullName);
        while (directories.TryPop(out var directory))
        {
            var attributes = TryGetAttributes(directory);
            if (attributes is null)
            {
                if (!create)
                    throw new DirectoryNotFoundException($"Directory not found: '{directory}'.");
                Directory.CreateDirectory(directory);
                attributes = File.GetAttributes(directory);
            }
            PackageArchiveService.EnsureNotLink(attributes.Value, directory);
            if ((attributes.Value & FileAttributes.Directory) == 0)
                throw new IOException($"Expected a directory at '{directory}'.");
        }
    }

    private static void EnsureAbsent(string path)
    {
        if (TryGetAttributes(path) is not null)
            throw new IOException($"Installation path already exists: '{path}'.");
    }

    private static void RemoveStagingDirectory(string path)
    {
        foreach (var child in Directory.EnumerateFileSystemEntries(path))
        {
            if (TryGetAttributes(child) is not { } attributes)
                continue;
            if ((attributes & FileAttributes.Directory) == 0)
                File.Delete(child);
            else if ((attributes & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(child); // Unlink only; never recurse into the target.
            else
                RemoveStagingDirectory(child);
        }
        Directory.Delete(path);
    }

    private static FileAttributes? TryGetAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void CheckFreeSpace(string appsPath, long requiredBytes)
    {
        var volume = Path.GetPathRoot(appsPath)!;
        // DriveInfo on Windows requires a drive root; UNC paths rely on write errors instead.
        // This is advisory: allocation overhead and concurrent writes can still exhaust space.
        if ((!OperatingSystem.IsWindows() || (volume.Length == 3 && volume[1] == ':')) &&
            new DriveInfo(volume).AvailableFreeSpace < requiredBytes)
            throw new IOException($"Not enough free space to install on '{volume}' (need {requiredBytes} bytes).");
    }
}
