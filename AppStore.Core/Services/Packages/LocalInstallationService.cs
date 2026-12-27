using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Project.Services.Packages;

public enum LocalInstallationStatus
{
    NotInstalled,
    MissingExecutable,
    Ready,
    StorageUnavailable,
    InstallationUnavailable,
    Started,
    StartFailed,
    Removed,
    InUse
}

public sealed record LocalInstallationResult(LocalInstallationStatus Status, Exception? Error = null);

/// <summary>
/// Works with the local folders laid out by <see cref="PackageInstaller"/>, never with store ZIPs.
/// The caller checks entitlement, confirms removal, and protects the storage tree and its ancestors
/// against untrusted concurrent edits, as for installation.
/// </summary>
public sealed class LocalInstallationService(Action<ProcessStartInfo>? startProcess = null)
{
    public LocalInstallationResult Check(string storageRoot, Guid userId, Guid appId, string entryExePath) =>
        FindExecutable(storageRoot, userId, appId, entryExePath).Result;

    /// <summary>Rechecks the selected EXE and starts it without waiting for it to exit.</summary>
    public LocalInstallationResult Open(string storageRoot, Guid userId, Guid appId, string entryExePath)
    {
        var (result, executable) = FindExecutable(storageRoot, userId, appId, entryExePath);
        if (executable is null)
            return result;

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false
        };
        try
        {
            if (startProcess is not null)
                startProcess(startInfo);
            else
            {
                using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("No process was started.");
            }
            return new(LocalInstallationStatus.Started);
        }
        catch (Exception ex) when (IsFileSystemError(ex) || ex is InvalidOperationException)
        {
            return new(LocalInstallationStatus.StartFailed, ex);
        }
    }

    /// <summary>
    /// Removes only the named installation, even if its EXE is missing. Refuses reparse points.
    /// Preflight catches known blockers before any deletion; removal is not transactional.
    /// </summary>
    internal sealed record RemovalIdentity(DateTime Creation, DateTime Write, uint Volume, ulong FileId);

    internal RemovalIdentity? GetRemovalIdentity(string storageRoot, Guid userId, Guid appId)
    {
        var (_, path) = FindInstallation(storageRoot, userId, appId);
        if (path is null) return null;
        try
        {
            RequireDirectory(path);
            if (!OperatingSystem.IsWindows())
                return new(Directory.GetCreationTimeUtc(path), Directory.GetLastWriteTimeUtc(path), 0, 0);
            using var handle = CreateFileW(ToExtendedWindowsPath(path), FileReadAttributes,
                FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return null;
            return new(Directory.GetCreationTimeUtc(path), Directory.GetLastWriteTimeUtc(path), info.VolumeSerialNumber,
                ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow);
        }
        catch (Exception ex) when (IsFileSystemError(ex)) { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeFileInfo
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh,
            VolumeSerialNumber, SizeHigh, SizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out NativeFileInfo information);

    internal LocalInstallationResult RemoveConfirmed(string storageRoot, Guid userId, Guid appId, RemovalIdentity expected)
    {
        if (GetRemovalIdentity(storageRoot, userId, appId) != expected)
            return new(LocalInstallationStatus.InstallationUnavailable);
        return Remove(storageRoot, userId, appId);
    }

    public LocalInstallationResult Remove(string storageRoot, Guid userId, Guid appId)
    {
        var (result, installation) = FindInstallation(storageRoot, userId, appId);
        if (installation is null)
            return result;

        try
        {
            if (OperatingSystem.IsWindows())
                installation = ToExtendedWindowsPath(installation);

            var (directories, files) = PlanRemoval(installation);
            foreach (var file in files)
            {
                GetSafeAttributes(file);
                File.Delete(file);
            }
            for (var i = directories.Count - 1; i >= 0; i--)
            {
                RequireDirectory(directories[i]);
                Directory.Delete(directories[i]); // Never recurse implicitly or continue after a deletion error.
            }
            return new(LocalInstallationStatus.Removed);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return new(IsSharingViolation(ex) ? LocalInstallationStatus.InUse : LocalInstallationStatus.InstallationUnavailable, ex);
        }
    }

    private static (List<string> Directories, List<string> Files) PlanRemoval(string installation)
    {
        var directories = new List<string>();
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(installation);
        while (pending.TryPop(out var directory))
        {
            RequireDirectory(directory);
            ProbeWindowsAccess(directory, DeleteAccess, directory: true);
            directories.Add(directory);
            foreach (var child in Directory.EnumerateFileSystemEntries(directory))
            {
                var attributes = GetSafeAttributes(child);
                if (attributes.HasFlag(FileAttributes.Directory))
                    pending.Push(child);
                else
                {
                    if (OperatingSystem.IsWindows() && attributes.HasFlag(FileAttributes.ReadOnly))
                        throw new UnauthorizedAccessException($"Cannot delete read-only file '{child}'.");
                    ProbeFileForRemoval(child);
                    files.Add(child);
                }
            }
        }
        return (directories, files);
    }

    private static void ProbeFileForRemoval(string file)
    {
        try
        {
            // An exclusive open detects active file handles. Request (but don't use) write access
            // to also detect executable images that remain mapped without a file handle.
            ProbeWindowsAccess(file, DeleteAccess | FileWriteData, share: FileShare.None);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
        {
            // A file can be deletable even when its ACL denies writes.
            ProbeWindowsAccess(file, DeleteAccess, share: FileShare.None);
        }
    }

    private static string InstalledEntryPath(string installation, string publishedEntry)
    {
        var marker = Path.Combine(installation, PackagePaths.InstalledEntry);
        try { GetSafeAttributes(marker); }
        catch (FileNotFoundException) { return publishedEntry; } // Installations from earlier versions.

        using var file = File.OpenRead(marker);
        var length = file.Length;
        if (length is 0 or > 4096)
            return string.Empty;
        var bytes = new byte[length];
        file.ReadExactly(bytes);
        try { return PackagePaths.Utf8.GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return string.Empty; }
    }

    private static (LocalInstallationResult Result, string? Path) FindExecutable(
        string storageRoot, Guid userId, Guid appId, string entryExePath)
    {
        ArgumentNullException.ThrowIfNull(entryExePath);
        var (result, installation) = FindInstallation(storageRoot, userId, appId);
        if (installation is null)
            return (result, null);

        try
        {
            var relativePath = PackagePaths.Normalize(InstalledEntryPath(installation, entryExePath), directory: false);
            if (!relativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return (new(LocalInstallationStatus.MissingExecutable), null);

            var parts = relativePath.Split('/');
            var path = installation;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                path = Path.Combine(path, parts[i]);
                var attributes = GetSafeAttributes(path);
                if (!attributes.HasFlag(FileAttributes.Directory))
                    return (new(LocalInstallationStatus.MissingExecutable), null);
                ProbeWindowsAccess(path, FileListDirectory, directory: true);
            }

            path = Path.Combine(path, parts[^1]);
            if (GetSafeAttributes(path).HasFlag(FileAttributes.Directory))
                return (new(LocalInstallationStatus.MissingExecutable), null);
            ProbeWindowsAccess(path, FileReadAttributes);
            return (new(LocalInstallationStatus.Ready), path);
        }
        catch (Exception ex) when (IsMissing(ex))
        {
            return (new(LocalInstallationStatus.MissingExecutable), null);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return (new(LocalInstallationStatus.InstallationUnavailable, ex), null);
        }
    }

    private static (LocalInstallationResult Result, string? Path) FindInstallation(string storageRoot, Guid userId, Guid appId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRoot);
        if (userId == Guid.Empty || appId == Guid.Empty)
            throw new ArgumentException("Installation requires nonempty user and app IDs.");

        var root = Path.GetFullPath(storageRoot);
        var users = Path.Combine(root, "Users");
        var failure = LocalInstallationStatus.StorageUnavailable;
        try
        {
            // Check from the volume down; do not resolve a path through an ancestor junction.
            var ancestors = new Stack<string>();
            for (DirectoryInfo? dir = new(root); dir is not null; dir = dir.Parent)
                ancestors.Push(dir.FullName);
            while (ancestors.TryPop(out var dir))
                RequireDirectory(dir);
            ProbeWindowsAccess(root, FileListDirectory, directory: true);
            RequireAccessibleDirectory(users);

            failure = LocalInstallationStatus.InstallationUnavailable;
            var user = Path.Combine(users, userId.ToString("D"));
            var apps = Path.Combine(user, "Apps");
            var installation = Path.Combine(apps, appId.ToString("D"));
            RequireAccessibleDirectory(user);
            RequireAccessibleDirectory(apps);
            RequireAccessibleDirectory(installation);
            return (new(LocalInstallationStatus.Ready), installation);
        }
        catch (Exception ex) when (IsMissing(ex))
        {
            return (new(LocalInstallationStatus.NotInstalled), null);
        }
        catch (Exception ex) when (IsFileSystemError(ex))
        {
            return (new(failure, ex), null);
        }
    }

    private static void RequireDirectory(string path)
    {
        if (!GetSafeAttributes(path).HasFlag(FileAttributes.Directory))
            throw new IOException($"Expected a directory at '{path}'.");
    }

    private static void RequireAccessibleDirectory(string path)
    {
        RequireDirectory(path);
        ProbeWindowsAccess(path, FileListDirectory, directory: true);
    }

    private static FileAttributes GetSafeAttributes(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Local installation path is a reparse point: '{path}'.");
        return attributes;
    }

    private static bool IsMissing(Exception ex) => ex is FileNotFoundException or DirectoryNotFoundException or
        Win32Exception { NativeErrorCode: 2 or 3 };

    private static bool IsFileSystemError(Exception ex) => ex is IOException or UnauthorizedAccessException or Win32Exception;

    private static bool IsSharingViolation(Exception ex)
    {
        var error = ex is Win32Exception win32 ? win32.NativeErrorCode : ex.HResult & 0xFFFF;
        return error is 32 or 33 or 1224; // Sharing violation, lock violation, or mapped file.
    }

    private const uint FileListDirectory = 0x0001;
    private const uint FileWriteData = 0x0002;
    private const uint FileReadAttributes = 0x0080;
    private const uint DeleteAccess = 0x00010000;

    private static string ToExtendedWindowsPath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
        path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    private static void ProbeWindowsAccess(string path, uint access, bool directory = false,
        FileShare share = FileShare.ReadWrite | FileShare.Delete)
    {
        if (!OperatingSystem.IsWindows())
            return;

        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000; // Required to open a directory handle.
        var nativePath = path.Length < 260 ? path : ToExtendedWindowsPath(path);

        // Opening the directory for list access checks its ACL without enumerating any entries.
        using var handle = CreateFileW(nativePath, access, share,
            IntPtr.Zero, openExisting, openReparsePoint | (directory ? backupSemantics : 0), IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new Win32Exception(error, $"Cannot access '{path}': {new Win32Exception(error).Message}");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr templateFile);
}
