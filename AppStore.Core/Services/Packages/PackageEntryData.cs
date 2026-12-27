using System.IO.Compression;

namespace Project.Services.Packages;

// A single bounded payload reader for ZIP publication, extraction, and directory hashing.
internal static class PackageEntryData
{
    internal const int BufferSize = 64 * 1024;
    private static readonly uint[] CrcTable = CreateCrcTable();

    internal static async Task<long> ReadZipAsync(Stream zip, PortableZipDirectory.Entry entry, byte[] buffer,
        long budget, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> consume, CancellationToken token)
    {
        zip.Position = entry.DataOffset;
        using var compressed = new ZipEntryStream(zip, entry.CompressedSize, strictEnd: entry.Method == 8);
        using var deflated = entry.Method == 8 ? new DeflateStream(compressed, CompressionMode.Decompress) : null;
        try
        {
            var bytes = await ReadAsync((Stream?)deflated ?? compressed, buffer,
                entry.IsDirectory ? null : entry.Path, entry.Size, budget, entry.Crc, consume, token).ConfigureAwait(false);
            if (compressed.Remaining != 0)
                throw new PackageValidationException(PackageValidationError.InvalidZip, $"ZIP compressed size mismatch for '{entry.Path}'.");
            return bytes;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            throw new PackageValidationException(PackageValidationError.InvalidZip, "ZIP data is invalid or truncated.", ex);
        }
    }

    internal static async Task<long> ReadAsync(Stream stream, byte[] buffer, string? path, long length,
        long budget, uint? expectedCrc, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> consume,
        CancellationToken token)
    {
        long bytesRead = 0;
        var crc = uint.MaxValue;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // Read at most one byte past the budget to distinguish exact-limit size from overflow.
            var remaining = budget - bytesRead;
            var read = await stream.ReadAsync(buffer.AsMemory(0,
                remaining >= buffer.Length ? buffer.Length : (int)remaining + 1), token).ConfigureAwait(false);
            if (read == 0)
                break;
            if (read > remaining)
                throw new PackageValidationException(PackageValidationError.SizeLimit, "Unpacked byte limit exceeded.");
            if (path is null || read > length - bytesRead)
                throw InvalidLength(path, expectedCrc.HasValue);
            bytesRead += read;
            if (expectedCrc.HasValue)
                for (var i = 0; i < read; i++)
                    crc = CrcTable[(byte)(crc ^ buffer[i])] ^ (crc >> 8);
            await consume(buffer.AsMemory(0, read), token).ConfigureAwait(false);
        }

        if (bytesRead != length)
            throw InvalidLength(path, expectedCrc.HasValue);
        if (expectedCrc is uint storedCrc && ~crc != storedCrc)
            throw new PackageValidationException(PackageValidationError.InvalidZip, $"ZIP CRC mismatch for '{path}'.");
        return bytesRead;
    }

    private static IOException InvalidLength(string? path, bool archive) => archive
        ? new PackageValidationException(PackageValidationError.InvalidZip,
            path is null ? "ZIP directory entry contains data." : $"ZIP payload length mismatch for '{path}'.")
        : new IOException($"Payload file length changed during hashing: '{path}'.");

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < table.Length; i++)
        {
            var crc = (uint)i;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
            table[i] = crc;
        }
        return table;
    }

    private sealed class ZipEntryStream(Stream zip, long length, bool strictEnd) : Stream
    {
        internal long Remaining { get; private set; } = length;
        public override bool CanRead => true;
        public override bool CanWrite => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = ReadCount(buffer.Length);
            return count == 0 ? 0 : Consumed(zip.Read(buffer[..count]));
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = ReadCount(buffer.Length);
            return count == 0 ? 0 : Consumed(await zip.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false));
        }

        private int ReadCount(int requested)
        {
            // If the inflater requests more data after consuming its entire range, it did not see a final block.
            if (requested != 0 && Remaining == 0 && strictEnd)
                throw new EndOfStreamException("Truncated DEFLATE entry.");
            // Supply the last byte separately so unused trailing bytes cannot all be hidden by read-ahead.
            var available = strictEnd && Remaining > 1 ? Remaining - 1 : Remaining;
            return (int)Math.Min(available, requested);
        }

        private int Consumed(int received)
        {
            if (received == 0)
                throw new EndOfStreamException("Truncated ZIP entry.");
            Remaining -= received;
            return received;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
