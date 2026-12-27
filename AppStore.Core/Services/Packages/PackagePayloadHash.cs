using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Project.Services.Packages;

/// <summary>
/// Version 1 hashes the ASCII domain marker, a little-endian uint32 file count, then for each file
/// in ordinal path order: uint32 UTF-8 path byte length, path bytes, uint64 file length, raw bytes.
/// Integers are little-endian; path separators are '/', case is preserved; directories are omitted.
/// </summary>
internal sealed class PackagePayloadHash : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly byte[] _buffer = new byte[PackageEntryData.BufferSize];
    private readonly long _limit;

    internal PackagePayloadHash(int fileCount, long limit)
    {
        _limit = limit;
        _hash.AppendData("AppStore.Payload.v1\0"u8);
        Span<byte> count = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(count, (uint)fileCount);
        _hash.AppendData(count);
    }

    internal long BytesRead { get; private set; }

    internal async Task AppendAsync(Stream stream, string path, long length, CancellationToken token)
    {
        AppendFileHeader(path, length);
        BytesRead += await PackageEntryData.ReadAsync(stream, _buffer, path, length, _limit - BytesRead,
            null, AppendBytes, token).ConfigureAwait(false);
    }

    internal async Task AppendZipEntryAsync(Stream zip, PortableZipDirectory.Entry entry, CancellationToken token)
    {
        if (!entry.IsDirectory)
            AppendFileHeader(entry.Path, entry.Size);
        BytesRead += await PackageEntryData.ReadZipAsync(zip, entry, _buffer, _limit - BytesRead,
            AppendBytes, token).ConfigureAwait(false);
    }

    private ValueTask AppendBytes(ReadOnlyMemory<byte> bytes, CancellationToken _)
    {
        _hash.AppendData(bytes.Span);
        return ValueTask.CompletedTask;
    }

    internal string GetHash() => Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();

    private void AppendFileHeader(string path, long length)
    {
        var pathBytes = PackagePaths.Utf8.GetBytes(path);
        Span<byte> integer = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(integer, (uint)pathBytes.Length);
        _hash.AppendData(integer[..4]);
        _hash.AppendData(pathBytes);
        BinaryPrimitives.WriteUInt64LittleEndian(integer, (ulong)length);
        _hash.AppendData(integer);
    }

    public void Dispose() => _hash.Dispose();
}
