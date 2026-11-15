using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SystemSpace;

internal sealed record FileTarget(string Id, string Path, string Root, string VolumeId,
    long Bytes, long LastWriteTicks, bool IsTemporary, bool CanRecycle);

internal sealed record AppTarget(string Id, string Name, int Pid, long StartTicks, nint Window);

internal sealed class Diagnostics : IDisposable
{
    private const long LargeFileBytes = 256L * 1024 * 1024;
    private const long IndexedFolderBytes = 16L * 1024 * 1024;
    private const int ListedItems = 24;
    private const int ListedCandidates = 120;
    private const int IndexedDirectories = 6_000;
    private const FileAttributes CloudAttributes =
        FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x440000;
    private const FileAttributes ExcludedAttributes = CloudAttributes | FileAttributes.System;
    private const FileAttributes ReviewOnlyAttributes = ExcludedAttributes |
        FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Encrypted;

    private static readonly EnumerationOptions ScanOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
    };

    private static readonly HashSet<string> ProtectedRootNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "$WinREAgent", "Windows", "Windows.old", "Program Files",
        "Program Files (x86)", "ProgramData", "System Volume Information", "Recovery",
        "Documents and Settings", "PerfLogs", "Config.Msi", "MSOCache", "pagefile.sys",
        "hiberfil.sys", "swapfile.sys", "DumpStack.log.tmp",
    };

    private static readonly HashSet<string> ExcludedApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "dwm", "csrss", "winlogon", "wininit", "lsass", "services", "svchost",
        "sihost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "SearchApp",
        "TextInputHost", "ApplicationFrameHost", "SystemSettings", "SecurityHealthSystray",
        "LockApp", "Taskmgr", "msedgewebview2",
    };

    private static readonly HashSet<string> TempExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".log", ".etl", ".dmp",
    };

    private static readonly Guid[] KnownFolders =
    [
        new("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
        new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Desktop
        new("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documents
        new("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Videos
        new("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Pictures
        new("4BD8D571-6D19-48D3-BE97-422220080E43"), // Music
    ];

    private readonly object _gate = new();
    private readonly object _sampleGate = new();
    private readonly int _sessionId = CurrentSessionId();
    private ScanResponse _response = new("idle", "idle", 0, 0, 0, "", [], [], []);
    private Dictionary<string, DiskEntry[]> _directories = new(StringComparer.Ordinal);
    private Dictionary<string, string> _locations = new(StringComparer.Ordinal);
    private Dictionary<string, FileTarget> _fileTargets = new(StringComparer.Ordinal);
    private Dictionary<string, AppTarget> _appTargets = new(StringComparer.Ordinal);
    private ProcessRow[] _processes = [];
    private VolumeRow[] _volumes = [];
    private long _lastSample;
    private CancellationTokenSource? _scan;
    private bool _restartRequested;
    private bool _disposed;

    public object Snapshot()
    {
        lock (_sampleGate)
        {
            var now = Environment.TickCount64;
            if (_lastSample == 0 || now - _lastSample >= 1_800)
            {
                (_processes, var apps) = SampleProcesses();
                _volumes = FindVolumes();
                lock (_gate)
                {
                    _appTargets = apps;
                }
                _lastSample = now;
            }

            var memory = MemoryStatus.Read();
            return new
            {
                at = DateTimeOffset.Now,
                memory = new
                {
                    totalBytes = memory?.Total ?? 0,
                    availableBytes = memory?.Available ?? 0,
                },
                volumes = _volumes,
                processes = _processes,
            };
        }
    }

    public object ScanStatus()
    {
        lock (_gate)
        {
            return _response;
        }
    }

    public object Directory(string id)
    {
        lock (_gate)
        {
            return new { entries = _directories.GetValueOrDefault(id) ?? [] };
        }
    }

    public FileTarget? GetFile(string id)
    {
        lock (_gate)
        {
            return _fileTargets.GetValueOrDefault(id);
        }
    }

    public AppTarget? GetApp(string id)
    {
        lock (_gate)
        {
            return _appTargets.GetValueOrDefault(id);
        }
    }

    public string? GetLocation(string id)
    {
        lock (_gate)
        {
            return _fileTargets.GetValueOrDefault(id)?.Path ?? _locations.GetValueOrDefault(id);
        }
    }

    public string? GetVolumeRoot(string volumeId)
    {
        if (volumeId.Length != 2 || !char.IsAsciiLetter(volumeId[0]) || volumeId[1] != ':')
        {
            return null;
        }

        return FindVolumes().Any(volume => volume.Id.Equals(volumeId, StringComparison.OrdinalIgnoreCase))
            ? char.ToUpperInvariant(volumeId[0]) + @":\" : null;
    }

    public long? GetFreeBytes(string volumeId)
    {
        var root = GetVolumeRoot(volumeId);
        if (root is null)
        {
            return null;
        }

        try
        {
            return new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception error) when (IsFileError(error))
        {
            return null;
        }
    }

    public void StartScan()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_scan is not null)
            {
                _restartRequested |= _scan.IsCancellationRequested;
                return;
            }

            var cancel = new CancellationTokenSource();
            _scan = cancel;
            _directories = new(StringComparer.Ordinal);
            _locations = new(StringComparer.Ordinal);
            _fileTargets = new(StringComparer.Ordinal);
            _response = new("running", "preparing", 0, 0, 0, "", [], [], []);
            _ = Task.Run(() => RunScan(cancel));
        }
    }

    public void CancelScan()
    {
        lock (_gate)
        {
            _restartRequested = false;
            _scan?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _restartRequested = false;
            _scan?.Cancel();
        }
    }

    private void RunScan(CancellationTokenSource cancellation)
    {
        var worker = new Scanner(this, cancellation.Token);
        try
        {
            worker.Run();
        }
        catch (OperationCanceledException)
        {
            worker.Finish("cancelled");
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            worker.Finish("error", "扫描中断。已经找到的结果仍可查看，也可以重新扫描。");
        }
        finally
        {
            lock (_gate)
            {
                _scan = null;
                cancellation.Dispose();
                if (_restartRequested)
                {
                    _restartRequested = false;
                    StartScan();
                }
            }
        }
    }

    private (ProcessRow[], Dictionary<string, AppTarget>) SampleProcesses()
    {
        var targets = new Dictionary<string, AppTarget>(StringComparer.Ordinal);
        var rows = new List<ProcessRow>();
        var processes = Process.GetProcesses();
        try
        {
            var sampled = new List<(Process Process, long WorkingSet)>(processes.Length);
            foreach (var process in processes)
            {
                try
                {
                    var workingSet = process.WorkingSet64;
                    if (process.Id > 0 && workingSet > 0)
                    {
                        sampled.Add((process, workingSet));
                    }
                }
                catch (Exception error) when (IsProcessError(error))
                {
                    // Processes may exit at any point in a snapshot.
                }
            }

            foreach (var candidate in sampled.OrderByDescending(item => item.WorkingSet).Take(24))
            {
                var process = candidate.Process;
                try
                {
                    var name = process.ProcessName;
                    var pid = process.Id;
                    var id = $"process-{pid}";
                    var canClose = false;
                    if (pid != Environment.ProcessId && !ExcludedApps.Contains(name))
                    {
                        try
                        {
                            var started = process.StartTime.ToUniversalTime().Ticks;
                            id = $"process-{pid}-{started}";
                            if (process.SessionId == _sessionId && process.MainWindowHandle is var window &&
                                window != 0)
                            {
                                var target = new AppTarget(id, name, pid, started, window);
                                canClose = NativeActions.CanCloseApp(target);
                                if (canClose)
                                {
                                    targets[id] = target;
                                }
                            }
                        }
                        catch (Exception error) when (IsProcessError(error))
                        {
                            // Showing a metric does not require permission to close the process.
                        }
                    }

                    rows.Add(new(id, name, pid, candidate.WorkingSet, canClose));
                }
                catch (Exception error) when (IsProcessError(error))
                {
                    // The process exited after the initial sample.
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }

        return ([.. rows], targets);
    }

    private static int CurrentSessionId()
    {
        using var current = Process.GetCurrentProcess();
        return current.SessionId;
    }

    private static bool IsProcessError(Exception error) =>
        error is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException;

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private static VolumeRow[] FindVolumes()
    {
        var volumes = new List<VolumeRow>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    var label = drive.VolumeLabel;
                    volumes.Add(new(drive.Name[..2], string.IsNullOrWhiteSpace(label) ? "本地磁盘" : label,
                        drive.TotalSize, drive.AvailableFreeSpace));
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                // Drives can go offline while a snapshot is being collected.
            }
        }

        return [.. volumes];
    }

    private static bool IsWithin(string path, string root, StringComparison comparison = StringComparison.OrdinalIgnoreCase) =>
        root.Length > 0 && path.Length > root.Length && path.StartsWith(root, comparison) &&
        (root.EndsWith(Path.DirectorySeparatorChar) || path[root.Length] == Path.DirectorySeparatorChar);

    private static string SafeDirectory(string? path, IReadOnlyList<VolumeRow> volumes)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return "";
        }

        try
        {
            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!volumes.Any(volume => IsWithin(fullPath, volume.Id + "\\")))
            {
                return "";
            }

            var cursor = fullPath;
            while (!Path.EndsInDirectorySeparator(cursor))
            {
                var attributes = File.GetAttributes(cursor);
                if ((attributes & (CloudAttributes | FileAttributes.Directory)) != FileAttributes.Directory)
                {
                    return "";
                }

                cursor = Path.GetDirectoryName(cursor) ?? "";
                if (cursor.Length == 0)
                {
                    return "";
                }
            }
            return fullPath;
        }
        catch (Exception error) when (IsFileError(error) || error is ArgumentException)
        {
            return "";
        }
    }

    private static string KnownFolderPath(Guid folder)
    {
        const uint doNotVerify = 0x4000;
        var result = SHGetKnownFolderPath(in folder, doNotVerify, 0, out var pointer);
        try
        {
            return result == 0 ? Marshal.PtrToStringUni(pointer) ?? "" : "";
        }
        finally
        {
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    private static string EntryId(string prefix, string path)
    {
        var hash = SHA256.HashData(MemoryMarshal.AsBytes(path.AsSpan()));
        return prefix + Convert.ToHexString(hash.AsSpan(0, 12));
    }

    private sealed class Scanner(Diagnostics owner, CancellationToken cancellation)
    {
        private readonly PriorityQueue<FileTarget, long> _temporary = new();
        private readonly PriorityQueue<FileTarget, long> _largeFiles = new();
        private readonly Dictionary<string, DiskEntry[]> _newDirectories = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _newLocations = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DiskEntry[]> _volumeEntries = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, LiveFolder> _liveFolders = [];
        private readonly DateTimeOffset _cutoff = DateTimeOffset.UtcNow.AddDays(-7);
        private string _phase = "preparing";
        private string _currentPath = "";
        private string _tempRoot = "";
        private FolderResult? _quickTemp;
        private string _profile = "";
        private string[] _reviewRoots = [];
        private string[] _syncedRoots = [];
        private VolumeRow[] _drives = [];
        private int _indexedFolders;
        private long _files;
        private long _folders;
        private long _excluded;
        private long _unavailable;
        private long _scannedBytes;
        private long _volumeScanBytes;
        private long _lastPublish;
        private long _temporaryBytes;
        private long _temporaryCount;
        private long _largeFileCount;
        private long _largeFileBytes;

        public void Run()
        {
            _drives = FindVolumes();
            foreach (var drive in _drives)
            {
                _volumeEntries[drive.Id] = [];
            }

            _profile = SafeDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), _drives);
            var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (IsWithin(localData, _profile))
            {
                _tempRoot = SafeDirectory(Path.Combine(localData, "Temp"), _drives);
            }

            string[] cloudRoots = ["OneDrive", "OneDriveConsumer", "OneDriveCommercial"];
            _syncedRoots = cloudRoots.Select(Environment.GetEnvironmentVariable)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Select(path => Path.TrimEndingDirectorySeparator(path!)).ToArray();
            _reviewRoots = [.. KnownFolders.Select(KnownFolderPath)
                .Select(path => SafeDirectory(path, _drives))
                .Where(path => IsWithin(path, _profile) &&
                    !path.Equals(localData, StringComparison.OrdinalIgnoreCase) && !IsWithin(path, localData) &&
                    !_syncedRoots.Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase) || IsWithin(path, root)))
                .Distinct(StringComparer.OrdinalIgnoreCase)];

            _phase = "priority";
            Publish(force: true);
            if (_tempRoot.Length > 0)
            {
                _quickTemp = Walk(_tempRoot, _tempRoot[..2], FolderDepth(_tempRoot));
                Publish(force: true);
            }

            _phase = "volumes";
            Publish(force: true);
            foreach (var drive in _drives)
            {
                cancellation.ThrowIfCancellationRequested();
                _volumeScanBytes = 0;
                _ = Walk(drive.Id + "\\", drive.Id, 0);
                Publish(force: true);
            }

            Finish("complete");
        }

        public void Finish(string status, string? error = null)
        {
            _phase = "done";
            _currentPath = "";
            Publish(force: true, status, error);
        }

        private FolderResult Walk(string path, string volumeId, int depth)
        {
            if (_quickTemp is { } cached && path.Equals(_tempRoot, StringComparison.Ordinal))
            {
                _volumeScanBytes += cached.Bytes;
                return cached;
            }

            if (depth >= 128)
            {
                _unavailable++;
                return default;
            }

            cancellation.ThrowIfCancellationRequested();
            _folders++;
            _currentPath = path;
            var children = new PriorityQueue<Branch, long>();
            if (_phase == "volumes" && depth is 1 or 2)
            {
                _liveFolders[depth] = new(volumeId, path, _volumeScanBytes, children);
            }
            Publish();
            var indexChildren = depth < 8;
            var inTemp = path.Equals(_tempRoot, StringComparison.Ordinal) ||
                IsWithin(path, _tempRoot, StringComparison.Ordinal);
            long bytes = 0;
            try
            {
                foreach (var item in OrderedItems(path, depth))
                {
                    var visited = _files + _folders + _excluded + _unavailable;
                    if (visited % 1_024 == 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        Publish();
                        if (visited % 4_096 == 0)
                        {
                            Thread.Sleep(1);
                        }
                    }

                    if ((item.Attributes & ExcludedAttributes) != 0 ||
                        (depth == 0 && ProtectedRootNames.Contains(item.Name)))
                    {
                        _excluded++;
                        continue;
                    }

                    if ((item.Attributes & FileAttributes.Directory) != 0)
                    {
                        var childPath = Path.Join(path, item.Name);
                        if (SkipSiblingProfile(path, childPath, volumeId))
                        {
                            _excluded++;
                            continue;
                        }

                        var result = Walk(childPath, volumeId, depth + 1);
                        bytes += result.Bytes;
                        if (depth == 0 || (indexChildren && result.Bytes > 0))
                        {
                            var added = AddBranch(children, childPath, item.Name, result.Bytes,
                                "folder", result.Node);
                            if (depth == 0 && added)
                            {
                                UpdateVolume(volumeId, children);
                                Publish();
                            }
                        }
                        continue;
                    }

                    _files++;
                    bytes += item.Bytes;
                    _scannedBytes += item.Bytes;
                    _volumeScanBytes += item.Bytes;
                    if (indexChildren || inTemp || item.Bytes >= LargeFileBytes)
                    {
                        var childPath = Path.Join(path, item.Name);
                        if (indexChildren)
                        {
                            AddBranch(children, childPath, item.Name, item.Bytes, "file", null);
                        }
                        RecordCandidate(childPath, volumeId, item, inTemp);
                    }
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                _unavailable++;
            }

            if (_phase == "volumes" && depth is 1 or 2)
            {
                _liveFolders.Remove(depth);
            }
            if (depth == 0)
            {
                UpdateVolume(volumeId, children);
                return new(bytes, null);
            }
            if (indexChildren && (depth < 3 || bytes >= IndexedFolderBytes) &&
                children.Count > 0 && _indexedFolders < IndexedDirectories)
            {
                _indexedFolders++;
                return new(bytes, new(MakeEntry(path, Path.GetFileName(path), bytes, "folder"),
                    children.UnorderedItems.Select(item => item.Element).ToArray()));
            }
            return new(bytes, null);
        }

        private IEnumerable<ScanItem> OrderedItems(string path, int depth)
        {
            var items = new FileSystemEnumerable<ScanItem>(path,
                static (ref FileSystemEntry entry) => new(entry.FileName.ToString(),
                    entry.Attributes, entry.Length, entry.LastWriteTimeUtc), ScanOptions);
            if (depth == 0)
            {
                return items.OrderBy(item => (item.Attributes & FileAttributes.Directory) == 0
                    ? 0 : item.Name.Equals("Users", StringComparison.OrdinalIgnoreCase) ? 1 : 2);
            }
            if (path.Equals(_profile, StringComparison.OrdinalIgnoreCase))
            {
                return items.OrderBy(item =>
                {
                    var known = Array.IndexOf(_reviewRoots, Path.Join(path, item.Name));
                    return known >= 0 ? known : _reviewRoots.Length;
                });
            }
            return items;
        }

        private bool SkipSiblingProfile(string parent, string path, string volumeId)
        {
            var conventionalUsers = volumeId + "\\Users";
            return parent.Equals(conventionalUsers, StringComparison.OrdinalIgnoreCase) &&
                !_profile.Equals(path, StringComparison.OrdinalIgnoreCase) &&
                !IsWithin(_profile, path);
        }

        private static int FolderDepth(string path) =>
            path.AsSpan(3).Count(Path.DirectorySeparatorChar) + 1;

        private void UpdateVolume(string id, PriorityQueue<Branch, long> branches)
        {
            var entries = branches.UnorderedItems.Select(item => item.Element).ToArray();
            _volumeEntries[id] = SortEntries(entries);
            foreach (var branch in entries)
            {
                _newLocations[branch.Entry.Id] = branch.Entry.Path;
                if (branch.Folder is not null)
                {
                    IndexFolder(branch.Folder);
                }
            }
        }

        private void IndexFolder(FolderNode folder)
        {
            // Each unique folder is indexed only once, even if found in the first pass.
            if (folder.Indexed)
            {
                return;
            }
            folder.Indexed = true;
            _newLocations[folder.Entry.Id] = folder.Entry.Path;
            _newDirectories[folder.Entry.Id] = SortEntries(folder.Children);
            foreach (var branch in folder.Children)
            {
                _newLocations[branch.Entry.Id] = branch.Entry.Path;
                if (branch.Folder is not null)
                {
                    IndexFolder(branch.Folder);
                }
            }
        }

        private static DiskEntry[] SortEntries(IEnumerable<Branch> branches) =>
            [.. branches.Select(branch => branch.Entry).OrderByDescending(entry => entry.Bytes)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)];

        private static DiskEntry MakeEntry(string path, string name, long bytes, string kind) =>
            new(EntryId(kind == "folder" ? "dir-" : "file-", path), name, path, bytes, kind);

        private DiskEntry LiveEntry(LiveFolder folder) =>
            MakeEntry(folder.Path, Path.GetFileName(folder.Path), _volumeScanBytes - folder.BytesBefore, "folder")
                with { IsPartial = true };

        private VolumeEntries[] PublishedVolumes()
        {
            if (!_liveFolders.TryGetValue(1, out var rootChild))
            {
                return [.. _volumeEntries.Select(volume => new VolumeEntries(volume.Key, volume.Value))];
            }

            DiskEntry? pending = null;
            foreach (var folder in _liveFolders.OrderByDescending(item => item.Key).Select(item => item.Value))
            {
                var branches = folder.Children.UnorderedItems.Select(item => item.Element).ToArray();
                foreach (var branch in branches)
                {
                    _newLocations[branch.Entry.Id] = branch.Entry.Path;
                    if (branch.Folder is not null)
                    {
                        IndexFolder(branch.Folder);
                    }
                }
                var row = LiveEntry(folder);
                _newLocations[row.Id] = row.Path;
                _newDirectories[row.Id] = AddLiveEntry(branches.Select(branch => branch.Entry), pending);
                pending = row;
            }

            return [.. _volumeEntries.Select(volume => new VolumeEntries(volume.Key,
                volume.Key == rootChild.VolumeId ? AddLiveEntry(volume.Value, pending) : volume.Value))];
        }

        private static DiskEntry[] AddLiveEntry(IEnumerable<DiskEntry> entries, DiskEntry? pending)
        {
            if (pending is { } row)
            {
                entries = entries.Append(row);
            }
            return [.. entries.OrderByDescending(entry => entry.Bytes).Take(ListedItems)];
        }

        private static bool AddBranch(PriorityQueue<Branch, long> queue, string path,
            string name, long bytes, string kind, FolderNode? folder)
        {
            if (!Fits(queue, ListedItems, bytes))
            {
                return false;
            }
            queue.Enqueue(new(folder?.Entry ?? MakeEntry(path, name, bytes, kind), folder), bytes);
            return true;
        }

        private static bool Fits<T>(PriorityQueue<T, long> queue, int limit, long bytes)
        {
            if (queue.Count < limit)
            {
                return true;
            }
            if (queue.TryPeek(out _, out var cutoff) && bytes > cutoff)
            {
                queue.Dequeue();
                return true;
            }
            return false;
        }

        private void RecordCandidate(string path, string volumeId, ScanItem item, bool insideTemp)
        {
            var canModify = (item.Attributes & ReviewOnlyAttributes) == 0;
            if (canModify && insideTemp && item.Bytes > 0 && item.Modified < _cutoff &&
                TempExtensions.Contains(Path.GetExtension(item.Name)))
            {
                _temporaryCount++;
                _temporaryBytes += item.Bytes;
                if (Fits(_temporary, ListedCandidates, item.Bytes))
                {
                    _temporary.Enqueue(new(EntryId("file-", path), path, _tempRoot,
                        volumeId, item.Bytes, item.Modified.UtcTicks, true, false), item.Bytes);
                }
                return;
            }
            if (item.Bytes < LargeFileBytes)
            {
                return;
            }

            _largeFileCount++;
            _largeFileBytes += item.Bytes;
            if (Fits(_largeFiles, ListedCandidates, item.Bytes))
            {
                var root = canModify && !insideTemp && !_syncedRoots.Any(folder => IsWithin(path, folder))
                    ? _reviewRoots.FirstOrDefault(folder => IsWithin(path, folder, StringComparison.Ordinal)) ?? ""
                    : "";
                _largeFiles.Enqueue(new(EntryId("file-", path), path, root,
                    volumeId, item.Bytes, item.Modified.UtcTicks, false, root.Length > 0),
                    item.Bytes);
            }
        }

        private void Publish(bool force = false, string status = "running", string? error = null)
        {
            var now = Environment.TickCount64;
            if (!force && now - _lastPublish < 350)
            {
                return;
            }

            var temporary = Ordered(_temporary);
            var largeFiles = Ordered(_largeFiles);
            var response = new ScanResponse(status, _phase, _files, _folders, _excluded + _unavailable, _currentPath,
                PublishedVolumes(),
                [.. temporary.Select(file => new TempFileRow(file.Id, Path.GetFileName(file.Path),
                    file.Path, file.Bytes, file.VolumeId))],
                [.. largeFiles.Select(Row)], error,
                _temporaryCount, _temporaryBytes, _largeFileCount, _largeFileBytes,
                _excluded, _unavailable, _scannedBytes);
            lock (owner._gate)
            {
                owner._fileTargets = temporary.Concat(largeFiles)
                    .ToDictionary(file => file.Id, StringComparer.Ordinal);
                foreach (var (id, entries) in _newDirectories)
                {
                    owner._directories[id] = entries;
                }
                foreach (var (id, path) in _newLocations)
                {
                    owner._locations[id] = path;
                }
                owner._response = response;
            }
            _newDirectories.Clear();
            _newLocations.Clear();
            _lastPublish = now;
        }

        private static FileTarget[] Ordered(PriorityQueue<FileTarget, long> queue) =>
            [.. queue.UnorderedItems.Select(item => item.Element)
                .OrderByDescending(file => file.Bytes).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

        private static FileRow Row(FileTarget file) =>
            new(file.Id, Path.GetFileName(file.Path), file.Path, file.Bytes, file.VolumeId, file.CanRecycle);
    }

    private sealed record ScanResponse(string Status, string Phase, long Files, long Folders,
        long Skipped, string CurrentPath, VolumeEntries[] Volumes, TempFileRow[] Temporary,
        FileRow[] LargeFiles, string? Error = null, long TemporaryCount = 0,
        long TemporaryBytes = 0, long LargeFileCount = 0, long LargeFileBytes = 0,
        long Excluded = 0, long Unavailable = 0, long ScannedBytes = 0);

    private readonly record struct VolumeRow(string Id, string Label, long TotalBytes, long FreeBytes);
    private readonly record struct ProcessRow(string Id, string Name, int Pid, long WorkingSetBytes, bool CanClose);
    private readonly record struct ScanItem(string Name, FileAttributes Attributes, long Bytes, DateTimeOffset Modified);
    private readonly record struct DiskEntry(string Id, string Name, string Path, long Bytes, string Kind, bool IsPartial = false);
    private readonly record struct TempFileRow(string Id, string Name, string Path, long Bytes, string VolumeId);
    private readonly record struct FileRow(string Id, string Name, string Path, long Bytes, string VolumeId, bool CanRecycle);
    private readonly record struct VolumeEntries(string Id, DiskEntry[] Entries);
    private readonly record struct FolderResult(long Bytes, FolderNode? Node);
    private readonly record struct Branch(DiskEntry Entry, FolderNode? Folder);
    private readonly record struct LiveFolder(string VolumeId, string Path, long BytesBefore,
        PriorityQueue<Branch, long> Children);
    private sealed record FolderNode(DiskEntry Entry, Branch[] Children)
    {
        public bool Indexed { get; set; }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);
}
