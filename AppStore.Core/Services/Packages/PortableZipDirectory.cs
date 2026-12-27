using System.Buffers.Binary;
using System.Text;

namespace Project.Services.Packages;

// Read both ZIP32 headers so flags, lengths, CRC and names cannot disagree between readers.
// Decompression itself is left to the BCL; offsets/lengths are validated before opening a payload.
internal static class PortableZipDirectory
{
    private const ushort DataDescriptor = 1 << 3;
    private const ushort EncryptionFlags = (1 << 0) | (1 << 6) | (1 << 13);
    private const ushort AcceptedFlags = (1 << 1) | (1 << 2) | DataDescriptor | (1 << 11);
    private const int EndSize = 22;
    private const int MaxNameBytes = 3 * 1024 + 1;

    internal sealed record Entry(string Path, bool IsDirectory, ushort Method, uint Crc,
        uint CompressedSize, uint Size, uint LocalOffset, ushort Flags, byte[] Name)
    {
        internal long DataOffset { get; set; }
    }

    internal static Entry[] Read(FileStream zip, int maxEntries, CancellationToken token)
    {
        try
        {
            return ReadDirectory(zip, maxEntries, token);
        }
        catch (Exception ex) when (ex is EndOfStreamException or DecoderFallbackException)
        {
            throw new PackageValidationException(PackageValidationError.InvalidZip, "ZIP data is invalid or truncated.", ex);
        }
    }

    private static Entry[] ReadDirectory(FileStream zip, int maxEntries, CancellationToken token)
    {
        if (zip.Length < EndSize)
            throw Invalid();
        if (zip.Length >= uint.MaxValue)
            throw Unsupported("Only ZIP32 archives are supported.");

        var tail = new byte[(int)Math.Min(zip.Length, EndSize + ushort.MaxValue)];
        zip.Position = zip.Length - tail.Length;
        zip.ReadExactly(tail);
        var end = FindEnd(tail, token);
        var directoryEnd = zip.Length - tail.Length + end;
        ReadOnlySpan<byte> footer = tail.AsSpan(end, EndSize);
        var count = U16(footer, 10);
        var length = U32(footer, 12);
        var start = U32(footer, 16);
        if (U16(footer, 4) != 0 || U16(footer, 6) != 0 || U16(footer, 8) != count ||
            count == ushort.MaxValue || length == uint.MaxValue || start == uint.MaxValue)
            throw Unsupported("ZIP64 and split archives are not supported.");
        if ((long)start + length != directoryEnd)
            throw Invalid();
        if (count > maxEntries)
            throw new PackageValidationException(PackageValidationError.EntryLimit, "ZIP entry limit exceeded.");

        var entries = new Entry[count];
        var paths = new PackagePaths.Index();
        zip.Position = start;
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = ReadEntry(zip, directoryEnd);
            paths.Add(entry.Path, entry.IsDirectory);
            entries[i] = entry;
        }
        if (zip.Position != directoryEnd)
            throw Invalid();

        Array.Sort(entries, (a, b) => a.LocalOffset.CompareTo(b.LocalOffset));
        if ((entries.Length == 0 ? start : entries[0].LocalOffset) != 0)
            throw Invalid();
        for (var i = 0; i < entries.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            ReadLocal(zip, entries[i], i + 1 < entries.Length ? entries[i + 1].LocalOffset : start);
        }
        return entries;
    }

    private static Entry ReadEntry(FileStream zip, long end)
    {
        Span<byte> header = stackalloc byte[46];
        ReadWithin(zip, header, end);
        if (U32(header, 0) != 0x02014b50)
            throw Invalid();
        var flags = U16(header, 8);
        var method = U16(header, 10);
        CheckEncodingAndMethod(flags, method);
        var compressed = U32(header, 20);
        var length = U32(header, 24);
        var offset = U32(header, 42);
        if (U16(header, 34) != 0 || compressed == uint.MaxValue || length == uint.MaxValue || offset == uint.MaxValue)
            throw Unsupported("ZIP64 and split archives are not supported.");
        if (method == 0 && compressed != length)
            throw Invalid();

        var nameLength = U16(header, 28);
        if (nameLength is 0 or > MaxNameBytes)
            throw new PackageValidationException(PackageValidationError.UnsafePath, "ZIP path has an invalid length.");
        var nameBytes = new byte[nameLength];
        ReadWithin(zip, nameBytes, end);
        var name = PackagePaths.Utf8.GetString(nameBytes);
        var directory = name[^1] is '/' or '\\';
        var attributes = U32(header, 38);
        var unixKind = (attributes >> 28) & 0xF;
        if ((attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
            (attributes & (uint)FileAttributes.Device) != 0 ||
            unixKind is not (0 or 4 or 8) ||
            (directory ? unixKind == 8 : unixKind == 4 || (attributes & (uint)FileAttributes.Directory) != 0))
            throw Unsupported($"ZIP entry is not a regular file or directory: '{name}'.");

        ReadExtras(zip, U16(header, 30), end);
        SkipWithin(zip, U16(header, 32), end);
        return new Entry(PackagePaths.Normalize(name, directory), directory, method, U32(header, 16), compressed,
            length, offset, flags, nameBytes);
    }

    private static void ReadLocal(FileStream zip, Entry entry, long end)
    {
        zip.Position = entry.LocalOffset;
        Span<byte> header = stackalloc byte[30];
        ReadWithin(zip, header, end);
        if (U32(header, 0) != 0x04034b50)
            throw Invalid();
        var flags = U16(header, 6);
        var method = U16(header, 8);
        CheckEncodingAndMethod(flags, method);
        var hasDescriptor = (flags & DataDescriptor) != 0;
        if (flags != entry.Flags || method != entry.Method || U16(header, 26) != entry.Name.Length ||
            !Matches(U32(header, 14), entry.Crc) || !Matches(U32(header, 18), entry.CompressedSize) ||
            !Matches(U32(header, 22), entry.Size))
            throw Invalid();
        var name = new byte[entry.Name.Length];
        ReadWithin(zip, name, end);
        if (!name.AsSpan().SequenceEqual(entry.Name))
            throw Invalid();
        ReadExtras(zip, U16(header, 28), end);
        entry.DataOffset = zip.Position;
        SkipWithin(zip, entry.CompressedSize, end);
        if (hasDescriptor)
        {
            var descriptorLength = end - zip.Position;
            if (descriptorLength is not (12 or 16))
                throw Invalid();
            Span<byte> descriptor = stackalloc byte[(int)descriptorLength];
            ReadWithin(zip, descriptor, end);
            if (descriptorLength == 16)
            {
                if (U32(descriptor, 0) != 0x08074b50)
                    throw Invalid();
                descriptor = descriptor[4..];
            }
            if (U32(descriptor, 0) != entry.Crc || U32(descriptor, 4) != entry.CompressedSize ||
                U32(descriptor, 8) != entry.Size)
                throw Invalid();
        }
        if (zip.Position != end)
            throw Invalid();

        bool Matches(uint local, uint central) => local == central || (hasDescriptor && local == 0);
    }

    private static void CheckEncodingAndMethod(ushort flags, ushort method)
    {
        if ((flags & EncryptionFlags) != 0 || method == 99)
            throw new PackageValidationException(PackageValidationError.EncryptedZip, "Encrypted ZIP archives are not supported.");
        if ((flags & ~AcceptedFlags) != 0 || method is not (0 or 8))
            throw Unsupported("Only plain stored and deflated ZIP entries are supported.");
    }

    private static void ReadExtras(FileStream zip, int length, long limit)
    {
        var end = zip.Position + length;
        if (end > limit)
            throw Invalid();
        Span<byte> header = stackalloc byte[4];
        while (zip.Position < end)
        {
            ReadWithin(zip, header, end);
            var tag = U16(header, 0);
            var size = U16(header, 2);
            if (tag is 0x0017 or 0x9901)
                throw new PackageValidationException(PackageValidationError.EncryptedZip, "ZIP encryption metadata is not supported.");
            // Permit only common timestamp/ownership metadata. Other extensions may carry alternate paths or links.
            if (tag is not (0x000a or 0x5455 or 0x5855 or 0x7855 or 0x7875) && !(tag == 0x000d && size == 12))
                throw Unsupported($"Unsupported ZIP extra field: 0x{tag:x4}.");
            SkipWithin(zip, size, end);
        }
    }

    private static int FindEnd(byte[] tail, CancellationToken token)
    {
        for (var i = tail.Length - EndSize; i >= 0; i--)
        {
            if ((i & 1023) == 0)
                token.ThrowIfCancellationRequested();
            if (U32(tail, i) == 0x06054b50 && U16(tail, i + 20) == tail.Length - i - EndSize)
                return i;
        }
        throw Invalid();
    }

    private static void ReadWithin(FileStream zip, Span<byte> bytes, long end)
    {
        if (bytes.Length > end - zip.Position)
            throw Invalid();
        zip.ReadExactly(bytes);
    }

    private static void SkipWithin(FileStream zip, long count, long end)
    {
        if (count > end - zip.Position)
            throw Invalid();
        zip.Position += count;
    }

    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
    private static PackageValidationException Invalid() => new(PackageValidationError.InvalidZip, "Malformed or inconsistent ZIP headers.");
    private static PackageValidationException Unsupported(string message) => new(PackageValidationError.UnsupportedEntry, message);
}
