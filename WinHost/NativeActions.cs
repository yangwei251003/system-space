using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SystemSpace;

internal sealed record OperationResult(string Status, string Detail);
internal sealed record RecycleInfo(long ItemCount, long Bytes, bool Available)
{
    internal string? VolumeName { get; init; }
}
internal sealed record FileStamp(uint VolumeSerial, ulong FileId, long CreationTime, long ChangeTime,
    long WriteTime, long LogicalBytes, long AllocationBytes, uint Attributes);

internal static class NativeActions
{
    private const uint DeleteAccess = 0x00010000;
    private const uint ReadAttributes = 0x0080;
    private const uint ShareRead = 0x0001;
    private const uint ShareWrite = 0x0002;
    private const uint ShareDelete = 0x0004;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint DirectoryAttribute = 0x10;
    private const uint ReparsePointAttribute = 0x400;
    private const uint OfflineAttribute = 0x1000;
    private const uint RecallOnOpen = 0x40000;
    private const uint RecallOnDataAccess = 0x400000;
    private const uint UnsafeAttributes =
        0x01 | 0x02 | 0x04 | ReparsePointAttribute | OfflineAttribute | RecallOnOpen | RecallOnDataAccess;
    private const int FileBasicInfo = 0;
    private const int FileStandardInfo = 1;
    private const int FileDispositionInfo = 4;
    private const int FixedDrive = 3;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const uint WmClose = 0x0010;
    private const uint GwOwner = 4;
    private const int Cancelled = unchecked((int)0x800704C7);
    private const int CopyEngineCancelled = unchecked((int)0x80270000);
    private const uint RecycleIfPossible = 0x80;

    private static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".log", ".etl", ".dmp"
    };

    private static readonly Guid RecycleBinFolderId = new("b7534046-3ecb-4c18-be4e-64cd4cb7d6ac");
    private static readonly Guid ShellItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    private static readonly Guid TransferSourceId = new("00adb003-bde9-45c6-8e29-d09f9353e108");
    private static readonly Guid TransferHandlerId = new("d5e346a1-f753-4932-b403-4574800e2498");

    internal static FileStamp? InspectFile(FileTarget target, bool isTemporary)
    {
        if (!TryGetTargetPaths(target, isTemporary, out var root, out var path))
            return null;

        using var pinned = PinnedDirectories.TryOpen(path);
        if (pinned is null)
            return null;

        using var file = OpenFile(path, deleteAccess: true, shareMode: 0);
        return ReadFileStamp(file, path, root, target, isTemporary);
    }

    internal static OperationResult DeleteTemp(FileTarget target, FileStamp stamp)
    {
        if (!TryGetTargetPaths(target, isTemporary: true, out var root, out var path))
            return Skipped("已离开允许清理的临时目录。");

        using var pinned = PinnedDirectories.TryOpen(path);
        if (pinned is null)
            return Skipped("无法核实目录位置。");

        using var file = OpenFile(path, deleteAccess: true, shareMode: 0);
        if (ReadFileStamp(file, path, root, target, isTemporary: true) != stamp)
            return Skipped("文件已变化、被占用或已移除。");

        // The same verified, exclusive handle is marked for deletion and closed on return.
        var disposition = new DispositionInformation { DeleteFile = 1 };
        return SetFileInformationByHandle(file, FileDispositionInfo, ref disposition, 1)
            ? Success("已永久清理临时文件。")
            : Failed("Windows 无法清理此文件。");
    }

    internal static OperationResult Recycle(FileTarget target, FileStamp stamp, nint owner)
    {
        if (!TryGetTargetPaths(target, isTemporary: false, out var root, out var path))
            return Skipped("文件已离开可回收的个人目录。");

        using var pinned = PinnedDirectories.TryOpen(path);
        if (pinned is null)
            return Skipped("无法核实目录位置。");

        using (var exclusive = OpenFile(path, deleteAccess: true, shareMode: 0))
        {
            if (ReadFileStamp(exclusive, path, root, target, isTemporary: false) != stamp)
                return Skipped("文件已变化、被占用或已移除。");
        }

        // The Shell needs delete sharing for the same-volume move. Preserve the verified parent
        // chain throughout the operation and continue to deny sharing for file content writes.
        using var file = OpenFile(path, deleteAccess: false, shareMode: ShareRead | ShareDelete);
        if (ReadFileStamp(file, path, root, target, isTemporary: false) != stamp)
            return Skipped("文件已变化、被占用或已移除。");

        IShellItem? source = null;
        IShellItem? directory = null;
        IShellItem? bin = null;
        IShellItem? result = null;
        ITransferSource? transfer = null;
        try
        {
            if (SHCreateItemFromParsingName(path, 0, in ShellItemId, out source) < 0 ||
                SHCreateItemFromParsingName(Path.GetDirectoryName(path)!, 0, in ShellItemId, out directory) < 0 ||
                SHGetKnownFolderItem(in RecycleBinFolderId, 0, 0, in ShellItemId, out bin) < 0 ||
                directory!.BindToHandler(0, in TransferHandlerId, in TransferSourceId, out transfer) < 0 ||
                source is null || bin is null || transfer is null)
                return Failed("无法访问 Windows 回收站。");

            if (ReadFileStamp(file, path, root, target, isTemporary: false) != stamp)
                return Skipped("文件已变化或已移除。");

            // RecycleItem and RemoveItem are distinct Shell operations. Only the former is called.
            var code = transfer.RecycleItem(source, bin, RecycleIfPossible, out result);
            if (code >= 0 && result is not null)
                return Success("已移入 Windows 回收站，可从回收站恢复。");

            return code is Cancelled or CopyEngineCancelled
                ? Skipped("已取消回收。")
                : Failed("此文件无法回收，请检查磁盘的回收站设置。");
        }
        catch (COMException)
        {
            return Failed("Windows 回收站操作失败。");
        }
        finally
        {
            if (result is not null) Marshal.ReleaseComObject(result);
            if (transfer is not null) Marshal.ReleaseComObject(transfer);
            if (bin is not null) Marshal.ReleaseComObject(bin);
            if (directory is not null) Marshal.ReleaseComObject(directory);
            if (source is not null) Marshal.ReleaseComObject(source);
        }
    }

    internal static RecycleInfo QueryRecycle(string root)
    {
        var volume = new StringBuilder(64);
        var info = new RecycleBinInformation { Size = Marshal.SizeOf<RecycleBinInformation>() };
        return IsFixedRoot(root) &&
            GetVolumeNameForVolumeMountPointW(root, volume, (uint)volume.Capacity) &&
            SHQueryRecycleBinW(root, ref info) == 0
            ? new RecycleInfo(info.ItemCount, info.Bytes, true) { VolumeName = volume.ToString() }
            : new RecycleInfo(0, 0, false);
    }

    internal static OperationResult EmptyRecycle(string root, nint owner, RecycleInfo expected)
    {
        if (!expected.Available || expected.ItemCount <= 0 || QueryRecycle(root) != expected)
            return Skipped("回收站已变化，请重新查看并确认。");

        // A drive root is required. Passing null to the Shell would empty all volumes.
        // Flags remain zero to retain the Windows confirmation and progress UI.
        var code = SHEmptyRecycleBinW(owner, root, 0);
        if (code == Cancelled || code == CopyEngineCancelled)
            return Skipped("已取消清空回收站。");
        if (code < 0)
            return Failed("Windows 回收站未能完成清空。");

        var after = QueryRecycle(root);
        return after.Available && after.ItemCount == 0
            ? Success("所选磁盘的回收站已清空。")
            : Failed("回收站仍有项目，请查看结果。");
    }

    internal static bool CanCloseApp(AppTarget target)
    {
        using var process = OpenVerifiedApp(target);
        return process is not null;
    }

    internal static OperationResult CloseApp(AppTarget target)
    {
        using var process = OpenVerifiedApp(target);
        if (process is null || GetWindowThreadProcessId(target.Window, out var pid) == 0 || pid != target.Pid)
            return Skipped("应用已关闭、窗口已变化或不适合关闭。");

        return PostMessageW(target.Window, WmClose, 0, 0)
            ? Success("已发送正常关闭请求。如出现保存提示，请在原应用中处理。")
            : Failed("Windows 未能发送关闭请求。");
    }

    private static SafeProcessHandle? OpenVerifiedApp(AppTarget target)
    {
        if (target.Pid <= 0 || target.Pid == Environment.ProcessId || target.Window == 0 ||
            !IsWindowVisible(target.Window) || !IsWindowEnabled(target.Window) ||
            GetWindow(target.Window, GwOwner) != 0 ||
            GetWindowThreadProcessId(target.Window, out var windowPid) == 0 || windowPid != target.Pid ||
            !ProcessIdToSessionId((uint)target.Pid, out var session) ||
            !ProcessIdToSessionId((uint)Environment.ProcessId, out var currentSession) || session == 0 ||
            session != currentSession)
            return null;

        var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)target.Pid);
        if (process.IsInvalid || !GetProcessTimes(process, out var created, out _, out _, out _) ||
            DateTime.FromFileTimeUtc(created).Ticks != target.StartTicks ||
            !SameUser(process) || !IsApplicationExecutable(process))
        {
            process.Dispose();
            return null;
        }
        return process;
    }

    private static bool SameUser(SafeProcessHandle process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
            return false;
        using (token)
        using (var candidate = new WindowsIdentity(token.DangerousGetHandle()))
        using (var current = WindowsIdentity.GetCurrent())
            return candidate.User is { } user && current.User is { } currentUser && user.Equals(currentUser);
    }

    private static bool IsApplicationExecutable(SafeProcessHandle process)
    {
        var path = new StringBuilder(1024);
        var size = (uint)path.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, path, ref size))
            return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return !string.IsNullOrWhiteSpace(windows) && !IsWithin(path.ToString(), windows);
    }

    private static bool TryGetTargetPaths(FileTarget target, bool isTemporary, out string root, out string path)
    {
        root = path = "";
        if (target.IsTemporary != isTemporary || (!isTemporary && !target.CanRecycle) ||
            !IsAbsoluteLocalPath(target.Root) || !IsAbsoluteLocalPath(target.Path))
            return false;

        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
        path = Path.GetFullPath(target.Path);
        var driveRoot = Path.GetPathRoot(path)!;
        if (!IsWithin(path, root) || !SamePath(driveRoot[..2], target.VolumeId) || !IsFixedRoot(driveRoot))
            return false;

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local))
            return false;

        if (isTemporary)
            return SamePath(root, Path.Combine(local, "Temp")) && TempExtensions.Contains(Path.GetExtension(path));

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(profile) || !IsWithin(root, profile) ||
            SamePath(root, local) || IsWithin(root, local))
            return false;

        foreach (var cloudVariable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            var cloudRoot = Environment.GetEnvironmentVariable(cloudVariable);
            if (!string.IsNullOrWhiteSpace(cloudRoot) && (SamePath(root, cloudRoot) || IsWithin(path, cloudRoot)))
                return false;
        }
        return true;
    }

    private static bool IsAbsoluteLocalPath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' &&
        !path.AsSpan(2).Contains(':') && !path.Contains('\0');

    private static bool IsFixedRoot(string path) =>
        path.Length == 3 && IsAbsoluteLocalPath(path) && GetDriveTypeW(path) == FixedDrive;

    private static bool SamePath(string left, string right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsWithin(string path, string directory) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + '\\', StringComparison.OrdinalIgnoreCase);

    private static SafeFileHandle OpenFile(string path, bool deleteAccess, uint shareMode) =>
        CreateFileW(ToExtendedPath(path), ReadAttributes | (deleteAccess ? DeleteAccess : 0),
            shareMode, 0, OpenExisting, OpenReparsePoint, 0);

    private static string ToExtendedPath(string path) => @"\\?\" + path;

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0)
            return null;
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0 || length >= buffer.Capacity)
                return null;
        }

        var resolved = buffer.ToString();
        return resolved.StartsWith(@"\\?\", StringComparison.Ordinal) && IsAbsoluteLocalPath(resolved[4..])
            ? resolved[4..]
            : null;
    }

    private static FileStamp? ReadFileStamp(SafeFileHandle handle, string path, string root,
        FileTarget target, bool isTemporary)
    {
        if (handle.IsInvalid ||
            !GetFileInformationByHandle(handle, out var metadata) ||
            (metadata.Attributes & (UnsafeAttributes | DirectoryAttribute)) != 0 ||
            metadata.NumberOfLinks != 1 ||
            FinalPath(handle) is not { } final || !SamePath(path, final) || !IsWithin(final, root) ||
            !GetBasicInfo(handle, FileBasicInfo, out var basic, (uint)Marshal.SizeOf<BasicInformation>()) ||
            !GetStandardInfo(handle, FileStandardInfo, out var standard, (uint)Marshal.SizeOf<StandardInformation>()) ||
            standard.DeletePending != 0 || standard.NumberOfLinks != 1 ||
            standard.EndOfFile != target.Bytes || standard.AllocationSize < 0 ||
            DateTime.FromFileTimeUtc(basic.LastWriteTime).Ticks != target.LastWriteTicks ||
            (isTemporary && DateTime.FromFileTimeUtc(basic.LastWriteTime) > DateTime.UtcNow.AddDays(-7)))
            return null;

        return new FileStamp(metadata.VolumeSerialNumber, ((ulong)metadata.FileIndexHigh << 32) | metadata.FileIndexLow,
            basic.CreationTime, basic.ChangeTime, basic.LastWriteTime, standard.EndOfFile, standard.AllocationSize,
            metadata.Attributes);
    }

    private static OperationResult Success(string detail) => new("success", detail);
    private static OperationResult Skipped(string detail) => new("skipped", detail);
    private static OperationResult Failed(string detail) => new("failed", detail);

    private sealed class PinnedDirectories : IDisposable
    {
        private readonly List<SafeFileHandle> _handles = [];

        internal static PinnedDirectories? TryOpen(string file)
        {
            var chain = new Stack<string>();
            for (var parent = Path.GetDirectoryName(file); parent is not null; parent = Path.GetDirectoryName(parent))
                chain.Push(parent);

            var result = new PinnedDirectories();
            foreach (var parent in chain)
            {
                var handle = CreateFileW(ToExtendedPath(parent), ReadAttributes, ShareRead | ShareWrite,
                    0, OpenExisting, OpenReparsePoint | BackupSemantics, 0);
                result._handles.Add(handle);
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
                    (info.Attributes & (DirectoryAttribute | ReparsePointAttribute | OfflineAttribute |
                        RecallOnOpen | RecallOnDataAccess)) != DirectoryAttribute ||
                    FinalPath(handle) is not { } final || !SamePath(final, parent))
                {
                    result.Dispose();
                    return null;
                }
            }
            return result;
        }

        public void Dispose()
        {
            foreach (var handle in _handles)
                handle.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        internal System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        internal System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        internal uint VolumeSerialNumber;
        internal uint FileSizeHigh;
        internal uint FileSizeLow;
        internal uint NumberOfLinks;
        internal uint FileIndexHigh;
        internal uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        internal long CreationTime;
        internal long LastAccessTime;
        internal long LastWriteTime;
        internal long ChangeTime;
        internal uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInformation
    {
        internal long AllocationSize;
        internal long EndOfFile;
        internal uint NumberOfLinks;
        internal byte DeletePending;
        internal byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispositionInformation
    {
        internal byte DeleteFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleBinInformation
    {
        internal int Size;
        internal long Bytes;
        internal long ItemCount;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out ITransferSource? result);
    }

    [ComImport, Guid("00adb003-bde9-45c6-8e29-d09f9353e108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetProperties(nint array);
        [PreserveSig] int OpenItem(IShellItem item, uint flags, in Guid iid, out nint result);
        [PreserveSig] int MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string name,
            uint flags, [MarshalAs(UnmanagedType.Interface)] out IShellItem? result);
        [PreserveSig] int RecycleItem(IShellItem item, IShellItem bin, uint flags,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem? result);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetBasicInfo(SafeFileHandle file, int type, out BasicInformation info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetStandardInfo(SafeFileHandle file, int type, out StandardInformation info, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int type, ref DispositionInformation info, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetDriveTypeW(string root);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, [Out] StringBuilder volume, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags,
        [Out] StringBuilder path, ref uint size);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderItem(in Guid folderId, uint flags, nint token, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string root, ref RecycleBinInformation info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHEmptyRecycleBinW(nint owner, string root, uint flags);
}
