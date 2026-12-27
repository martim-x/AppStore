using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Project.Services.Packages;
using Xunit;

namespace AppStore.UnitTests;

public sealed class LocalInstallationTests : IDisposable
{
    private const string EntryExe = "bin/main.exe";
    private readonly string _fixture = Directory.CreateDirectory(Path.Combine(
        Environment.GetEnvironmentVariable("APPSTORE_LOCAL_INSTALLATION_TEST_TEMP") ?? Path.GetTempPath(),
        $"appstore-local-{Guid.NewGuid():N}")).FullName;
    private readonly Guid _user = Guid.NewGuid();
    private readonly Guid _otherUser = Guid.NewGuid();
    private readonly Guid _app = Guid.NewGuid();
    private readonly LocalInstallationService _service = new();

    private string Root => Path.Combine(_fixture, "Store");
    private string InstallPath(Guid user) => Path.Combine(Root, "Users", user.ToString("D"), "Apps", _app.ToString("D"));
    private string ExePath(Guid user) => Path.Combine(InstallPath(user), "bin", "main.exe");
    private string ZipPath => Path.Combine(Root, "Packages", $"{_app:D}.zip");

    [Fact]
    public void CheckDistinguishesMissingFolderMissingExeAndRestoredExe()
    {
        Assert.Equal(LocalInstallationStatus.NotInstalled, _service.Check(Root, _user, _app, EntryExe).Status);
        var exe = WriteFile(ExePath(_user), "test placeholder");
        var config = WriteFile(Path.Combine(InstallPath(_user), "editor.ini"), "custom settings");
        Assert.Equal(LocalInstallationStatus.Ready, _service.Check(Root, _user, _app, EntryExe).Status);
        Assert.Equal(LocalInstallationStatus.NotInstalled, _service.Check(Root, _otherUser, _app, EntryExe).Status);

        var backup = Path.Combine(_fixture, "backup.exe");
        File.Move(exe, backup);
        Assert.Equal(LocalInstallationStatus.MissingExecutable, _service.Check(Root, _user, _app, EntryExe).Status);
        File.Move(backup, exe);
        Assert.Equal(LocalInstallationStatus.Ready, _service.Check(Root, _user, _app, EntryExe).Status);
        Assert.Equal("custom settings", File.ReadAllText(config));
    }

    [Theory]
    [InlineData(true, LocalInstallationStatus.StorageUnavailable)]
    [InlineData(false, LocalInstallationStatus.InstallationUnavailable)]
    public void CheckDistinguishesSharedFromLocalDirectoryAccessDenied(bool shared, LocalInstallationStatus expected)
    {
        if (!OperatingSystem.IsWindows())
            return; // Windows DACL test.

        WriteFile(ExePath(_user), "test placeholder");
        WriteFile(ExePath(_otherUser), "test placeholder");
        WithListAccessDenied(shared ? Root : InstallPath(_user), () =>
        {
            Assert.Equal(expected, _service.Check(Root, _user, _app, EntryExe).Status);
            Assert.Equal(shared ? expected : LocalInstallationStatus.Ready,
                _service.Check(Root, _otherUser, _app, EntryExe).Status);
        });
    }

    [Theory]
    [InlineData("bin/main.exe")]
    [InlineData(@"bin\main.exe")]
    public void OpenStartsOnlySelectedExeWithoutReadingZipOrOtherInstalledFiles(string entryExe)
    {
        var exe = WriteFile(ExePath(_user), "test placeholder");
        var config = WriteFile(Path.Combine(InstallPath(_user), "editor.ini"), "original");
        File.WriteAllText(config, "user changes");
        Assert.False(File.Exists(ZipPath));

        using var locked = File.Open(config, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var launch = new List<ProcessStartInfo>();
        var service = new LocalInstallationService(launch.Add);
        Assert.Equal(LocalInstallationStatus.Started, service.Open(Root, _user, _app, entryExe).Status);
        var startInfo = Assert.Single(launch);
        Assert.Equal(exe, startInfo.FileName);
        Assert.Equal(Path.GetDirectoryName(exe), startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
    }

    [Fact]
    public void OpenRechecksExeAndReportsProcessStartErrorSeparately()
    {
        var exe = WriteFile(ExePath(_user), "test placeholder");
        var error = new Win32Exception(193); // Not a valid Windows application.
        var calls = 0;
        var service = new LocalInstallationService(_ => { calls++; throw error; });
        Assert.Equal(LocalInstallationStatus.Ready, service.Check(Root, _user, _app, EntryExe).Status);

        var backup = Path.Combine(_fixture, "backup.exe");
        File.Move(exe, backup);
        Assert.Equal(LocalInstallationStatus.MissingExecutable, service.Open(Root, _user, _app, EntryExe).Status);
        Assert.Equal(0, calls);

        File.Move(backup, exe);
        var result = service.Open(Root, _user, _app, EntryExe);
        Assert.Equal(LocalInstallationStatus.StartFailed, result.Status);
        Assert.Same(error, result.Error);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("../outside.exe")]
    [InlineData(@"C:\outside.exe")]
    [InlineData("bin/main.exe:stream")]
    public void OpenDoesNotStartAnUnsafeRelativePath(string entryExe)
    {
        WriteFile(ExePath(_user), "test placeholder");
        var service = new LocalInstallationService(_ => throw new InvalidOperationException("Must not start"));
        Assert.Equal(LocalInstallationStatus.InstallationUnavailable, service.Open(Root, _user, _app, entryExe).Status);
    }

    [Fact]
    public void RemoveDeletesOnlyTheRequestedInstallationEvenWithoutItsExe()
    {
        WriteFile(Path.Combine(InstallPath(_user), "user-data", "document.txt"), "current user's document");
        var otherUserExe = WriteFile(ExePath(_otherUser), "other account");
        var otherAppExe = WriteFile(Path.Combine(Path.GetDirectoryName(InstallPath(_user))!,
            Guid.NewGuid().ToString("D"), "bin", "main.exe"), "another app");
        var stage = WriteFile(Path.Combine(Path.GetDirectoryName(InstallPath(_user))!, ".install-not-complete",
            "bin", "main.exe"), "staging");
        WriteFile(ZipPath, "store package");

        Assert.Equal(LocalInstallationStatus.Removed, _service.Remove(Root, _user, _app).Status);
        Assert.False(Directory.Exists(InstallPath(_user)));
        Assert.Equal(LocalInstallationStatus.NotInstalled, _service.Check(Root, _user, _app, EntryExe).Status);
        Assert.Equal(LocalInstallationStatus.NotInstalled, _service.Remove(Root, _user, _app).Status);
        Assert.Equal("other account", File.ReadAllText(otherUserExe));
        Assert.Equal("another app", File.ReadAllText(otherAppExe));
        Assert.Equal("staging", File.ReadAllText(stage));
        Assert.Equal("store package", File.ReadAllText(ZipPath));
    }

    [Theory]
    [InlineData(FileShare.Read)]
    [InlineData(FileShare.Read | FileShare.Delete)]
    public void RemoveReportsSharingViolationAndPreservesFilesUntilLockIsReleased(FileShare sharing)
    {
        if (!OperatingSystem.IsWindows())
            return; // Windows sharing modes govern whether files can be deleted while open.

        var exe = WriteFile(ExePath(_user), "test placeholder");
        var config = WriteFile(Path.Combine(InstallPath(_user), "editor.ini"), "custom settings");
        var document = WriteFile(Path.Combine(InstallPath(_user), "data", "doc.txt"), "user document");
        using (File.Open(exe, FileMode.Open, FileAccess.Read, sharing))
        {
            Assert.Equal(LocalInstallationStatus.Ready, _service.Check(Root, _user, _app, EntryExe).Status);
            Assert.Equal(LocalInstallationStatus.InUse, _service.Remove(Root, _user, _app).Status);
            Assert.Equal("test placeholder", File.ReadAllText(exe));
            Assert.Equal("custom settings", File.ReadAllText(config));
            Assert.Equal("user document", File.ReadAllText(document));
        }

        Assert.Equal(LocalInstallationStatus.Removed, _service.Remove(Root, _user, _app).Status);
        Assert.False(Directory.Exists(InstallPath(_user)));
    }

    [Fact]
    public void RemovePreservesFilesWhenExeImageIsMappedWithoutAnOpenFileHandle()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var exe = ExePath(_user);
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.Copy(Environment.ProcessPath!, exe);
        var config = WriteFile(Path.Combine(InstallPath(_user), "editor.ini"), "custom settings");

        // Simulate the Windows loader's mapped image; the copied EXE is never executed.
        using (var image = MapImage(exe))
        {
            Assert.Equal(LocalInstallationStatus.InUse, _service.Remove(Root, _user, _app).Status);
            Assert.True(File.Exists(exe));
            Assert.Equal("custom settings", File.ReadAllText(config));
        }

        Assert.Equal(LocalInstallationStatus.Removed, _service.Remove(Root, _user, _app).Status);
    }

    private static SafeMemoryMappedFileHandle MapImage(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const uint secImagePageReadOnly = 0x01000002;
        var image = CreateFileMappingW(file, IntPtr.Zero, secImagePageReadOnly, 0, 0, IntPtr.Zero);
        Assert.False(image.IsInvalid, $"CreateFileMappingW: {Marshal.GetLastPInvokeError()}");
        return image;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeMemoryMappedFileHandle CreateFileMappingW(SafeFileHandle file, IntPtr attributes,
        uint protect, uint maximumSizeHigh, uint maximumSizeLow, IntPtr name);

    [Theory]
    [InlineData("storage", LocalInstallationStatus.StorageUnavailable)]
    [InlineData("installation", LocalInstallationStatus.InstallationUnavailable)]
    [InlineData("bin", LocalInstallationStatus.InstallationUnavailable)]
    public void NeitherOpenNorRemoveFollowsJunctions(string linkedDirectory, LocalInstallationStatus expected)
    {
        var link = linkedDirectory switch
        {
            "storage" => Root,
            "installation" => InstallPath(_user),
            _ => Path.GetDirectoryName(ExePath(_user))!
        };
        var outside = Path.Combine(_fixture, "outside");
        var target = WriteFile(Path.Combine(outside, Path.GetRelativePath(link, ExePath(_user))), "outside installation");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CreateDirectoryLink(link, outside);
        try
        {
            var service = new LocalInstallationService(_ => throw new InvalidOperationException("Must not start"));
            Assert.Equal(expected, service.Open(Root, _user, _app, EntryExe).Status);
            Assert.Equal(expected, service.Remove(Root, _user, _app).Status);
            Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal("outside installation", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    [Fact]
    public void OpenIgnoresUnrelatedJunctionButRemoveRefusesTreeWithoutDeletingItsFiles()
    {
        var exe = WriteFile(ExePath(_user), "test placeholder");
        var outside = Path.Combine(_fixture, "outside");
        var target = WriteFile(Path.Combine(outside, "doc.txt"), "outside installation");
        var link = Path.Combine(InstallPath(_user), "data");
        CreateDirectoryLink(link, outside);
        try
        {
            var launches = new List<ProcessStartInfo>();
            var service = new LocalInstallationService(launches.Add);
            Assert.Equal(LocalInstallationStatus.Started, service.Open(Root, _user, _app, EntryExe).Status);
            Assert.Single(launches);
            Assert.Equal(LocalInstallationStatus.InstallationUnavailable, service.Remove(Root, _user, _app).Status);
            Assert.Equal("test placeholder", File.ReadAllText(exe));
            Assert.Equal("outside installation", File.ReadAllText(target));
        }
        finally
        {
            Directory.Delete(link);
        }
    }

    private static void CreateDirectoryLink(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        // Junctions do not require Windows symlink creation privileges.
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var process = Process.Start(new ProcessStartInfo(cmd, $"/d /c mklink /J \"{path}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        })!;
        Assert.True(process.WaitForExit(10_000), "mklink did not exit.");
        Assert.True(process.ExitCode == 0, process.StandardError.ReadToEnd());
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    }

    [SupportedOSPlatform("windows")]
    private static void WithListAccessDenied(string path, Action action)
    {
        var directory = new DirectoryInfo(path);
        var permissions = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var deny = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        permissions.AddAccessRule(deny);
        directory.SetAccessControl(permissions);
        try { action(); }
        finally
        {
            permissions.RemoveAccessRuleSpecific(deny);
            directory.SetAccessControl(permissions);
        }
    }

    private static string WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose() => Directory.Delete(_fixture, recursive: true);
}
