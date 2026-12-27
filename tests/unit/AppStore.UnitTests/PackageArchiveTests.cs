using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Project.Services.Packages;
using Xunit;

namespace AppStore.UnitTests.Services;

public sealed class PackageArchiveTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(), $"appstore-package-{Guid.NewGuid():N}")).FullName;

    [Fact]
    public async Task ReportsZipAndActualPayloadSizeAndSelectsSingleNestedExe()
    {
        var zip = CreateZip(("bin/", ""), (@"bin\App.EXE", "app"), ("data.txt", "привет"), ("empty.cfg", ""));
        var result = await new PackageArchiveService().CheckZipAsync(zip);

        Assert.Equal(new FileInfo(zip).Length, result.ZipSizeBytes);
        Assert.Equal(15, result.UnpackedSizeBytes);
        Assert.Equal(new[] { "bin/App.EXE" }, result.ExecutablePaths);
        Assert.Equal("bin/App.EXE", result.EntryExePath);
        Assert.False(result.RequiresExecutableSelection);
        Assert.Matches("^[0-9a-f]{64}$", result.PayloadSha256);
    }

    [Fact]
    public async Task ListsAllFullExePathsWithoutSelectingOneWhenAmbiguous()
    {
        var zip = CreateZip(("z/start.exe", "z"), ("a/start.exe", "a"), ("false.exe.txt", "b"), ("directory.exe/", ""));
        var result = await new PackageArchiveService().CheckZipAsync(zip);

        Assert.Equal(new[] { "a/start.exe", "z/start.exe" }, result.ExecutablePaths);
        Assert.Null(result.EntryExePath);
        Assert.True(result.RequiresExecutableSelection);
    }

    [Fact]
    public async Task HashMatchesExtractedDirectoryAndIgnoresZipOrderCompressionAndDirectoryMarkers()
    {
        var files = new[] { ("Ресурсы/data.bin", "data"), ("bin/main.exe", "exe"), ("settings.ini", "") };
        var first = CreateZip(CompressionLevel.Optimal, files);
        var second = CreateZip(CompressionLevel.NoCompression, files.Reverse().Append(("bin/", ""))
            .Append(("empty/", "")).ToArray());
        var flattenedSeparators = CreateZip(files.Select(file => (file.Item1.Replace('/', '\\'), file.Item2)).ToArray());
        var extracted = Path.Combine(_root, "install");
        ZipFile.ExtractToDirectory(second, extracted);
        var service = new PackageArchiveService();
        var expected = (await service.CheckZipAsync(first)).PayloadSha256;

        Assert.Equal(expected, (await service.CheckZipAsync(second)).PayloadSha256);
        Assert.Equal(expected, (await service.CheckZipAsync(flattenedSeparators)).PayloadSha256);
        Assert.Equal(expected, await service.ComputeDirectorySha256Async(extracted));

        File.WriteAllText(Path.Combine(extracted, "Ресурсы", "data.bin"), "DATA");
        Assert.NotEqual(expected, await service.ComputeDirectorySha256Async(extracted));
    }

    [Fact]
    public async Task UsesStableVersionOneHashFormat()
    {
        var zip = CreateZip(("bin/Main.exe", "ABC"));
        var result = await new PackageArchiveService().CheckZipAsync(zip);
        Assert.Equal("c6d79fb6c911c8059000705690aee53d4f401a3f0825fb9c7c5225e13a4a2910", result.PayloadSha256);
    }

    [Fact]
    public async Task HashDistinguishesAmbiguousPathAndContentBoundaries()
    {
        var service = new PackageArchiveService();
        var first = await service.CheckZipAsync(CreateZip(("a", "bc"), ("main.exe", "m")));
        var second = await service.CheckZipAsync(CreateZip(("ab", "c"), ("main.exe", "m")));
        Assert.NotEqual(first.PayloadSha256, second.PayloadSha256);
    }

    [Theory]
    [InlineData("../outside.exe")]
    [InlineData(".APPSTORE-ENTRY/main.exe")]
    [InlineData("bin/../main.exe")]
    [InlineData("bin/./main.exe")]
    [InlineData("/main.exe")]
    [InlineData(@"C:\main.exe")]
    [InlineData("C:main.exe")]
    [InlineData(@"\\host\share\main.exe")]
    [InlineData(@"\\?\C:\main.exe")]
    [InlineData("bin//main.exe")]
    [InlineData("main.exe:stream")]
    [InlineData("bin./main.exe")]
    [InlineData("bin /main.exe")]
    [InlineData("main.exe ")]
    [InlineData("bad?name.exe")]
    [InlineData("bad\u0001name.exe")]
    [InlineData("NUL.txt/main.exe")]
    [InlineData("aux .txt")]
    [InlineData("COM¹.exe")]
    [InlineData("CONOUT$.exe")]
    [InlineData("LONGFI~1.exe")]
    public async Task RejectsUnsafeWindowsPaths(string name) =>
        await Reject(CreateZip((name, "bytes")), PackageValidationError.UnsafePath);

    [Theory]
    [InlineData("bin/main.exe", "bin/main.exe")]
    [InlineData("bin/main.exe", @"bin\Main.EXE")]
    [InlineData("bin", "bin/main.exe")]
    [InlineData("bin/main.exe", "bin")]
    [InlineData("BIN/main.exe", "bin/data.txt")]
    [InlineData("bin/", "bin/")]
    [InlineData("bin/", "bin")]
    public async Task RejectsDuplicatesAndFileDirectoryConflicts(string first, string second) =>
        await Reject(CreateZip((first, first.EndsWith('/') ? "" : "one"), (second, second.EndsWith('/') ? "" : "two")),
            PackageValidationError.PathConflict);

    [Theory]
    [InlineData(unchecked((int)0xA1FF0000))] // Unix symlink
    [InlineData(0x00000400)] // Windows reparse point
    [InlineData(0x10000000)] // Unix FIFO
    public async Task RejectsLinksAndSpecialEntries(int attributes) =>
        await Reject(CreateZip(CompressionLevel.Optimal, attributes, ("main.exe", "target")),
            PackageValidationError.UnsupportedEntry);

    [Fact]
    public async Task RejectsDataHiddenInDirectoryEntries() =>
        await Reject(CreateZip(("main.exe", "x"), ("bin/", "hidden")), PackageValidationError.InvalidZip);

    [Fact]
    public async Task RejectsZipWithoutExe() =>
        await Reject(CreateZip(("bin.exe/", ""), ("bin.exe/main.dll", "dll")), PackageValidationError.MissingExecutable);

    [Fact]
    public async Task RejectsEmptyArchivesAndZeroBytePayloads()
    {
        await Reject(CreateZip(), PackageValidationError.EmptyPayload);
        await Reject(CreateZip(("dir/", "")), PackageValidationError.EmptyPayload);
        await Reject(CreateZip(("main.exe", "")), PackageValidationError.EmptyPayload);
    }

    [Fact]
    public async Task CountsAllArchiveEntriesIncludingDirectoriesAtTheLimit()
    {
        var service = new PackageArchiveService(new PackageArchiveLimits(MaxEntries: 2));
        await service.CheckZipAsync(CreateZip(("main.exe", "x")));
        await service.CheckZipAsync(CreateZip(("dir/", ""), ("main.exe", "x")));
        await Reject(CreateZip(("dir/", ""), ("main.exe", "x"), ("data", "y")), PackageValidationError.EntryLimit, service);
    }

    [Fact]
    public async Task BoundsActualUnpackedBytesEvenWhenDeflateMetadataUnderreportsThem()
    {
        var service = new PackageArchiveService(new PackageArchiveLimits(MaxUnpackedBytes: 8));
        await service.CheckZipAsync(CreateZip(("main.exe", "1234567")));
        Assert.Equal(8, (await service.CheckZipAsync(CreateZip(("main.exe", "1234"), ("data", "5678")))).UnpackedSizeBytes);
        await Reject(CreateZip(("main.exe", "1234"), ("data", "56789")), PackageValidationError.SizeLimit, service);
        var forged = CreateZip(("main.exe", new string('x', 200_000)));
        var bytes = File.ReadAllBytes(forged);
        var central = CentralOffset(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(central + 24), 3);
        File.WriteAllBytes(forged, bytes);
        await Reject(forged, PackageValidationError.SizeLimit, service);
    }

    [Fact]
    public async Task RejectsCorruptPayloadWithIntactSizesAndHeaders()
    {
        var zip = CreateZip(CompressionLevel.NoCompression, ("main.exe", "ABCDE"));
        var bytes = File.ReadAllBytes(zip);
        var dataOffset = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26))
            + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        bytes[dataOffset] ^= 0x01;
        File.WriteAllBytes(zip, bytes);
        await Reject(zip, PackageValidationError.InvalidZip);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task RejectsEncryptionFlagsInEitherHeader(bool local, bool central, bool empty)
    {
        var zip = CreateZip(CompressionLevel.NoCompression, ("main.exe", empty ? "" : "ABC"));
        var bytes = File.ReadAllBytes(zip);
        if (local)
            bytes[6] |= 1;
        if (central)
            bytes[CentralOffset(bytes) + 8] |= 1;
        File.WriteAllBytes(zip, bytes);
        await Reject(zip, PackageValidationError.EncryptedZip);
    }

    [Fact]
    public async Task RejectsConflictingLocalAndCentralFileNames()
    {
        var zip = CreateZip(("main.exe", "ABC"));
        var bytes = File.ReadAllBytes(zip);
        bytes[30] = (byte)'X';
        File.WriteAllBytes(zip, bytes);
        await Reject(zip, PackageValidationError.InvalidZip);
    }

    [Fact]
    public async Task ReadsStreamingZipWithDataDescriptor()
    {
        using var buffer = new NonSeekableZipBuffer();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("main.exe").Open())
            entry.Write("ABC"u8);
        var path = Path.Combine(_root, "descriptor.zip");
        var bytes = buffer.ToArray();
        Assert.NotEqual(0, bytes[6] & 8);
        File.WriteAllBytes(path, bytes);
        var result = await new PackageArchiveService().CheckZipAsync(path);
        Assert.Equal(3, result.UnpackedSizeBytes);
        Assert.Equal("main.exe", result.EntryExePath);
    }

    [Fact]
    public async Task RejectsDeflateWithoutFinalBlockEvenIfSizeAndCrcMatch()
    {
        var zip = CreateZip(("main.exe", "ABC"));
        var bytes = File.ReadAllBytes(zip);
        var offset = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26))
            + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        Assert.Equal(1, bytes[offset] & 1);
        bytes[offset] &= 0xfe;
        File.WriteAllBytes(zip, bytes);
        await Reject(zip, PackageValidationError.InvalidZip);
    }

    [Fact]
    public async Task RejectsExtraCompressedBytesAfterTheFinalDeflateBlock()
    {
        var zip = CreateZip(("main.exe", "ABC"));
        var bytes = File.ReadAllBytes(zip);
        var central = CentralOffset(bytes);
        var compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(18));
        var extended = new byte[bytes.Length + 1];
        bytes.AsSpan(0, central).CopyTo(extended);
        bytes.AsSpan(central).CopyTo(extended.AsSpan(central + 1));
        BinaryPrimitives.WriteUInt32LittleEndian(extended.AsSpan(18), compressedSize + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(extended.AsSpan(central + 21), compressedSize + 1);
        BinaryPrimitives.WriteInt32LittleEndian(extended.AsSpan(extended.Length - 6), central + 1);
        File.WriteAllBytes(zip, extended);
        await Reject(zip, PackageValidationError.InvalidZip);
    }

    [Fact]
    public async Task RejectsTruncatedAndNonZipFiles()
    {
        var zip = CreateZip(("main.exe", "exe"));
        var bytes = File.ReadAllBytes(zip);
        File.WriteAllBytes(zip, bytes[..^4]);
        await Reject(zip, PackageValidationError.InvalidZip);
        File.WriteAllText(zip, "not a zip");
        await Reject(zip, PackageValidationError.InvalidZip);
    }

    [Fact]
    public async Task RejectsMissingAndLockedZipAsIoErrors()
    {
        var service = new PackageArchiveService();
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.CheckZipAsync(Path.Combine(_root, "missing.zip")));
        var zip = CreateZip(("main.exe", "x"));
        using var locked = File.Open(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        await Assert.ThrowsAsync<IOException>(() => service.CheckZipAsync(zip));
    }

    [Fact]
    public async Task HonorsCancellationBeforeOpeningAnArchiveOrEnumeratingAFolder()
    {
        var service = new PackageArchiveService();
        var token = new CancellationToken(canceled: true);
        var missing = Path.Combine(_root, "missing");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckZipAsync(missing, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ComputeDirectorySha256Async(missing, token));
    }

    private static int CentralOffset(byte[] bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(bytes.Length - 6));

    private static async Task Reject(string zip, PackageValidationError error, PackageArchiveService? service = null)
    {
        var exception = await Assert.ThrowsAsync<PackageValidationException>(
            () => (service ?? new PackageArchiveService()).CheckZipAsync(zip));
        Assert.Equal(error, exception.Error);
    }

    private string CreateZip(params (string Path, string Content)[] files) => CreateZip(CompressionLevel.Optimal, files);

    private string CreateZip(CompressionLevel compression, params (string Path, string Content)[] files) =>
        CreateZip(compression, null, files);

    private string CreateZip(CompressionLevel compression, int? attributes, params (string Path, string Content)[] files)
    {
        var path = Path.Combine(_root, $"{Guid.NewGuid():N}.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files)
        {
            var entry = archive.CreateEntry(name, compression);
            if (attributes.HasValue)
                entry.ExternalAttributes = attributes.Value;
            using var stream = entry.Open();
            stream.Write(Encoding.UTF8.GetBytes(content));
        }
        return path;
    }

    private sealed class NonSeekableZipBuffer : MemoryStream
    {
        public override bool CanSeek => false;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
