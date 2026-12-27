namespace Project.Services.Packages;

/// <summary>Maximum ZIP records (including explicit directories) and bytes produced by reading the payload.</summary>
public sealed record PackageArchiveLimits(int MaxEntries = 20_000, long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024);

public sealed class PackageArchiveResult
{
    internal PackageArchiveResult(long zipSizeBytes, long unpackedSizeBytes, string[] executablePaths, string payloadSha256)
    {
        ZipSizeBytes = zipSizeBytes;
        UnpackedSizeBytes = unpackedSizeBytes;
        ExecutablePaths = Array.AsReadOnly(executablePaths);
        PayloadSha256 = payloadSha256;
    }

    public long ZipSizeBytes { get; }
    public long UnpackedSizeBytes { get; }
    public IReadOnlyList<string> ExecutablePaths { get; }
    public string? EntryExePath => ExecutablePaths.Count == 1 ? ExecutablePaths[0] : null;
    public bool RequiresExecutableSelection => ExecutablePaths.Count > 1;
    public string PayloadSha256 { get; }
}

public enum PackageValidationError
{
    InvalidZip,
    EncryptedZip,
    UnsupportedEntry,
    UnsafePath,
    PathConflict,
    EmptyPayload,
    MissingExecutable,
    EntryLimit,
    SizeLimit,
    SizeMismatch,
    PayloadHashMismatch
}

/// <summary>Package rejection; OS access errors and cancellation are propagated separately.</summary>
public sealed class PackageValidationException : IOException
{
    internal PackageValidationException(PackageValidationError error, string message, Exception? inner = null)
        : base(message, inner) => Error = error;

    public PackageValidationError Error { get; }
}
