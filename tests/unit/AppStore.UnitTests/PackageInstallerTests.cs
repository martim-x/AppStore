using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Project.Services.Packages;
using Xunit;

namespace AppStore.UnitTests.Services;

public sealed class PackageInstallerTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(
        Environment.GetEnvironmentVariable("TMPDIR") ?? Path.GetTempPath(), $"appstore-install-{Guid.NewGuid():N}")).FullName;
    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _app = Guid.NewGuid();
    private string ZipPath => Path.Combine(_root, "Packages", $"{_app:D}.zip");
    private string AppsPath(Guid user) => Path.Combine(_root, "Users", user.ToString("D"), "Apps");
    private string InstalledPath(Guid user) => Path.Combine(AppsPath(user), _app.ToString("D"));

    [Fact]
    public async Task InstallsNestedExeAndResourcesWithProgress()
    {
        var package = await PublishAsync((@"bin\nested\main.exe", "program"), ("data/resource.txt", "привет"), ("empty/", ""));
        var reports = new List<PackageInstallProgress>();

        var installed = await InstallAsync(package, @"bin\nested\main.exe", progress: new InlineProgress(reports.Add));

        Assert.Equal(InstalledPath(_user), installed);
        Assert.Equal("program", File.ReadAllText(Path.Combine(installed, "bin", "nested", "main.exe")));
        Assert.Equal("привет", File.ReadAllText(Path.Combine(installed, "data", "resource.txt")));
        Assert.True(Directory.Exists(Path.Combine(installed, "empty")));
        Assert.Equal(0, reports[0].UnpackedBytes);
        Assert.Equal(package.UnpackedSizeBytes, reports[^1].UnpackedBytes);
        Assert.All(reports, report => Assert.Equal(package.UnpackedSizeBytes, report.TotalUnpackedBytes));
        Assert.Equal(reports.OrderBy(report => report.UnpackedBytes), reports);
        Assert.Equal(new[] { installed }, Directory.GetFileSystemEntries(AppsPath(_user)));
        Assert.True(File.Exists(ZipPath));
    }

    [Fact]
    public async Task CancelsDuringCopyAndCanRetryWithoutTouchingOtherFiles()
    {
        var package = await PublishAsync(("bin/main.exe", new string('x', 512 * 1024)));
        var foreign = Directory.CreateDirectory(Path.Combine(AppsPath(_user), ".install-foreign")).FullName;
        var document = Path.Combine(foreign, "keep.txt");
        File.WriteAllText(document, "mine");
        using var cts = new CancellationTokenSource();
        long copied = 0;
        var progress = new InlineProgress(report =>
        {
            Assert.False(Directory.Exists(InstalledPath(_user)));
            if (report.UnpackedBytes <= 0)
                return;
            copied = report.UnpackedBytes;
            cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InstallAsync(package, progress: progress, token: cts.Token));

        Assert.InRange(copied, 1, package.UnpackedSizeBytes - 1);
        Assert.Equal(new[] { foreign }, Directory.GetFileSystemEntries(AppsPath(_user)));
        Assert.Equal("mine", File.ReadAllText(document));
        Assert.Equal(InstalledPath(_user), await InstallAsync(package));
        Assert.Equal("mine", File.ReadAllText(document));
    }

    [Fact]
    public async Task RepeatDoesNotOverwriteExistingInstallOrUserDocument()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        var installed = await InstallAsync(package);
        File.WriteAllText(Path.Combine(installed, "bin", "main.exe"), "modified");
        File.WriteAllText(Path.Combine(installed, "notes.txt"), "user data");

        await Assert.ThrowsAnyAsync<IOException>(() => InstallAsync(package));

        Assert.Equal("modified", File.ReadAllText(Path.Combine(installed, "bin", "main.exe")));
        Assert.Equal("user data", File.ReadAllText(Path.Combine(installed, "notes.txt")));
        Assert.Equal(new[] { installed }, Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Fact]
    public async Task DoesNotReplaceFileAtInstallationPath()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        Directory.CreateDirectory(AppsPath(_user));
        File.WriteAllText(InstalledPath(_user), "user document");

        await Assert.ThrowsAnyAsync<IOException>(() => InstallAsync(package));

        Assert.Equal("user document", File.ReadAllText(InstalledPath(_user)));
        Assert.Equal(new[] { InstalledPath(_user) }, Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Fact]
    public async Task RejectsPayloadMismatchAfterExtractingAndRemovesStaging()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        var changed = await PublishAsync(("bin/main.exe", "PROGRAM"));
        Assert.Equal(package.UnpackedSizeBytes, changed.UnpackedSizeBytes);
        Assert.NotEqual(package.PayloadSha256, changed.PayloadSha256);
        long copied = 0;

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => new PackageInstaller().InstallAsync(
            _root, _user, _app, "bin/main.exe", changed.ZipSizeBytes, package.UnpackedSizeBytes, package.PayloadSha256,
            new InlineProgress(report => copied = report.UnpackedBytes)));

        Assert.Equal(PackageValidationError.PayloadHashMismatch, error.Error);
        Assert.Equal(package.UnpackedSizeBytes, copied);
        Assert.Empty(Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Fact]
    public async Task ReportsMissingZipWithoutCreatingUserDirectories()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        File.Delete(ZipPath);
        Directory.Delete(Path.GetDirectoryName(ZipPath)!);

        var error = await Assert.ThrowsAsync<FileNotFoundException>(() => InstallAsync(package));

        Assert.Equal(ZipPath, error.FileName);
        Assert.False(Directory.Exists(Path.Combine(_root, "Users")));
    }

    [Fact]
    public async Task SamePackageInstallsSeparatelyForTwoAccounts()
    {
        var otherUser = Guid.NewGuid();
        var package = await PublishAsync(("bin/main.exe", "program"));
        var first = await InstallAsync(package);
        File.WriteAllText(Path.Combine(first, "notes.txt"), "first account only");

        var second = await InstallAsync(package, user: otherUser);

        Assert.Equal(InstalledPath(otherUser), second);
        Assert.Equal("program", File.ReadAllText(Path.Combine(second, "bin", "main.exe")));
        Assert.False(File.Exists(Path.Combine(second, "notes.txt")));
        Assert.Equal("first account only", File.ReadAllText(Path.Combine(first, "notes.txt")));
    }

    [Fact]
    public async Task ConcurrentInstallsHaveOneWinnerAndLeaveNoStaging()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        using var overlap = new Barrier(2);
        var progress = new InlineProgress(report =>
        {
            if (report.UnpackedBytes == 0)
                Assert.True(overlap.SignalAndWait(TimeSpan.FromSeconds(15)), "Both installs must reach extraction.");
        });

        var results = await Task.WhenAll(RunAsync(), RunAsync());

        Assert.Single(results, installed => installed);
        Assert.Equal(new[] { InstalledPath(_user) }, Directory.GetFileSystemEntries(AppsPath(_user)));
        Assert.Equal("program", File.ReadAllText(Path.Combine(InstalledPath(_user), "bin", "main.exe")));

        Task<bool> RunAsync() => Task.Run(async () =>
        {
            try
            {
                await InstallAsync(package, progress: progress);
                return true;
            }
            catch (IOException ex) when (ex is not PackageValidationException && Directory.Exists(InstalledPath(_user)))
            {
                return false;
            }
        });
    }

    [Theory]
    [InlineData("bin/absent.exe")]
    [InlineData("bin/not-an-exe.txt")]
    [InlineData("bin/directory.exe")]
    public async Task RequiresSelectedExecutableToBeAFile(string selected)
    {
        var package = await PublishAsync(("bin/main.exe", "program"), ("bin/not-an-exe.txt", "data"), ("bin/directory.exe/", ""));

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => InstallAsync(package, selected));

        Assert.Equal(PackageValidationError.MissingExecutable, error.Error);
        Assert.False(Directory.Exists(InstalledPath(_user)));
        if (Directory.Exists(AppsPath(_user)))
            Assert.Empty(Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Theory]
    [InlineData(-1, 0, PackageValidationError.SizeMismatch)]
    [InlineData(1, 0, PackageValidationError.SizeMismatch)]
    [InlineData(0, -1, PackageValidationError.SizeLimit)]
    [InlineData(0, 1, PackageValidationError.SizeMismatch)]
    public async Task EnforcesPublishedByteCounts(int zipDifference, int unpackedDifference, PackageValidationError reason)
    {
        var package = await PublishAsync(("bin/main.exe", "program"));

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => new PackageInstaller().InstallAsync(
            _root, _user, _app, "bin/main.exe", package.ZipSizeBytes + zipDifference,
            package.UnpackedSizeBytes + unpackedDifference, package.PayloadSha256));

        Assert.Equal(reason, error.Error);
        Assert.False(Directory.Exists(InstalledPath(_user)));
        if (Directory.Exists(AppsPath(_user)))
            Assert.Empty(Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Fact]
    public async Task RefusesArchivePathTraversalEvenWithPlausibleMetadata()
    {
        WriteZip(("../../../escape.exe", "program"));

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => new PackageInstaller().InstallAsync(
            _root, _user, _app, "bin/main.exe", new FileInfo(ZipPath).Length, 7, new string('0', 64)));

        Assert.Equal(PackageValidationError.UnsafePath, error.Error);
        Assert.False(Directory.Exists(Path.Combine(_root, "Users")));
    }

    [Fact]
    public async Task RejectsCorruptedZipEntryAndLeavesNoInstallation()
    {
        WriteZip(CompressionLevel.NoCompression, ("bin/main.exe", "program"));
        var metadata = await new PackageArchiveService().CheckZipAsync(ZipPath);
        var bytes = File.ReadAllBytes(ZipPath);
        var payloadOffset = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26)) +
            BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
        bytes[payloadOffset] ^= 0x20;
        File.WriteAllBytes(ZipPath, bytes);

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => InstallAsync(metadata));

        Assert.Equal(PackageValidationError.InvalidZip, error.Error);
        Assert.Contains("CRC", error.Message);
        Assert.Empty(Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Theory]
    [InlineData("Packages")]
    [InlineData("Users")]
    [InlineData("Apps")]
    public async Task RefusesJunctionsOnSourceAndDestinationPaths(string junction)
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        var document = Path.Combine(outside, "keep.txt");
        File.WriteAllText(document, "mine");
        var link = junction == "Apps" ? AppsPath(_user) : Path.Combine(_root, junction);
        if (junction == "Packages")
        {
            File.Move(ZipPath, Path.Combine(outside, Path.GetFileName(ZipPath)));
            Directory.Delete(link);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CreateDirectoryLink(link, outside);

        try
        {
            var error = await Assert.ThrowsAsync<PackageValidationException>(() => InstallAsync(package));

            Assert.Equal(PackageValidationError.UnsupportedEntry, error.Error);
            Assert.Equal(junction == "Packages" ? 2 : 1, Directory.GetFileSystemEntries(outside).Length);
            Assert.Equal("mine", File.ReadAllText(document));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public async Task DoesNotTraverseAStagingJunctionDuringExtractionOrCleanup()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        var outside = Directory.CreateDirectory(Path.Combine(_root, "outside")).FullName;
        var document = Path.Combine(outside, "keep.txt");
        File.WriteAllText(document, "mine");
        var progress = new InlineProgress(report =>
        {
            if (report.UnpackedBytes == 0)
                CreateDirectoryLink(Path.Combine(Assert.Single(Directory.GetDirectories(AppsPath(_user))), "bin"), outside);
        });

        var error = await Assert.ThrowsAsync<PackageValidationException>(() => InstallAsync(package, progress: progress));

        Assert.Equal(PackageValidationError.UnsupportedEntry, error.Error);
        Assert.Equal(new[] { document }, Directory.GetFileSystemEntries(outside));
        Assert.Equal("mine", File.ReadAllText(document));
        Assert.Empty(Directory.GetFileSystemEntries(AppsPath(_user)));
    }

    [Fact]
    public async Task RefusesWhenDestinationVolumeCannotHoldReportedSize()
    {
        var package = await PublishAsync(("bin/main.exe", "program"));
        var impossibleSize = new DriveInfo(Path.GetPathRoot(_root)!).TotalSize + 1;

        var error = await Assert.ThrowsAsync<IOException>(() => new PackageInstaller(
            new PackageArchiveLimits(MaxUnpackedBytes: impossibleSize)).InstallAsync(
                _root, _user, _app, "bin/main.exe", package.ZipSizeBytes, impossibleSize, package.PayloadSha256));

        Assert.Contains("Not enough free space", error.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "Users")));
    }

    private static void CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        // A junction is a real NTFS reparse point and does not require symlink privileges.
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{path}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;
        Assert.True(process.WaitForExit(10_000), "mklink did not exit.");
        Assert.True(process.ExitCode == 0, process.StandardError.ReadToEnd());
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    }

    private async Task<PackageArchiveResult> PublishAsync(params (string Path, string Text)[] entries)
    {
        WriteZip(entries);
        return await new PackageArchiveService().CheckZipAsync(ZipPath);
    }

    private void WriteZip(params (string Path, string Text)[] entries) => WriteZip(CompressionLevel.Optimal, entries);

    private void WriteZip(CompressionLevel compression, params (string Path, string Text)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ZipPath)!);
        using var stream = File.Create(ZipPath);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (path, text) in entries)
        {
            using var entry = zip.CreateEntry(path, compression).Open();
            entry.Write(Encoding.UTF8.GetBytes(text));
        }
    }

    private Task<string> InstallAsync(PackageArchiveResult package, string entryExePath = "bin/main.exe",
        Guid? user = null, IProgress<PackageInstallProgress>? progress = null, CancellationToken token = default) =>
        new PackageInstaller().InstallAsync(_root, user ?? _user, _app, entryExePath,
            package.ZipSizeBytes, package.UnpackedSizeBytes, package.PayloadSha256, progress, token);

    private sealed class InlineProgress(Action<PackageInstallProgress> report) : IProgress<PackageInstallProgress>
    {
        public void Report(PackageInstallProgress value) => report(value);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
