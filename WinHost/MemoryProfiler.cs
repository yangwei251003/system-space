using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SystemSpace;

internal sealed record ProcessMemory(int Pid, string Name, long PrivateResidentBytes, long PrivateCommitBytes, long WorkingSetBytes);

internal sealed record ApplicationMemory(string Id, string Name, int ProcessCount, long PrivateResidentBytes,
    long PrivateCommitBytes, ProcessMemory[] Processes);

internal sealed record AppFootprint(long PrivateResidentBytes, long PrivateCommitBytes, int ProcessCount);

internal sealed record ProcessProfile(ApplicationMemory[] Applications, AppFootprint? AppFootprint);

internal static class MemoryProfiler
{
    private const int ShownGroups = 25;
    private const int ShownChildren = 32;
    private const int MaxAncestorDepth = 32;
    private const uint ProcessSnapshot = 0x00000002;
    private const uint QueryLimitedInformation = 0x00001000;
    private const string AppId = "system-space";
    private const string WebViewExecutable = "msedgewebview2";

    private static readonly Dictionary<string, string> KnownApplications = new(StringComparer.OrdinalIgnoreCase)
    {
        ["brave"] = "Brave",
        ["chatgpt"] = "ChatGPT",
        ["chrome"] = "Google Chrome",
        ["code"] = "Visual Studio Code",
        ["codex"] = "Codex",
        ["firefox"] = "Firefox",
        ["msedge"] = "Microsoft Edge",
        ["opera"] = "Opera",
    };

    private static readonly HashSet<string> HelperExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "bun", "cmd", "conhost", "crashpad_handler", "deno", "electron", "git",
        "git-remote-https", "node", "node_repl", "openconsole", "powershell", "pwsh", "python", "pythonw",
        "rg", "uv", "uvx", "msedgewebview2",
    };

    private static readonly HashSet<string> WindowsBrokers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ctfmon", "dllhost", "dwm", "explorer", "runtimebroker", "searchhost", "services", "sihost",
        "shellexperiencehost", "svchost", "system", "taskhostw", "wininit", "winlogon",
    };

    internal static ProcessProfile Read(int[] ownWebViewPids)
    {
        var ownWebView = ownWebViewPids.ToHashSet();
        var sampled = ReadProcesses();
        var groups = sampled.Values
            .GroupBy(process => IdentifyGroup(process, sampled, ownWebView))
            .Select(group => new ApplicationMemory(
                group.Key.Id,
                group.Key.Name,
                group.Count(),
                group.Sum(process => process.Memory.PrivateResidentBytes),
                group.Sum(process => process.Memory.PrivateCommitBytes),
                group.OrderByDescending(process => process.Memory.PrivateResidentBytes)
                    .ThenBy(process => process.Memory.Pid)
                    .Take(ShownChildren)
                    .Select(process => process.Memory)
                    .ToArray()))
            .OrderByDescending(group => group.PrivateResidentBytes)
            .ThenBy(group => group.Id, StringComparer.Ordinal)
            .ToArray();

        var own = groups.FirstOrDefault(group => group.Id == AppId);
        var footprint = own is null ? null : new AppFootprint(own.PrivateResidentBytes, own.PrivateCommitBytes, own.ProcessCount);
        return new ProcessProfile(groups.Take(ShownGroups).ToArray(), footprint);
    }

    private static Dictionary<int, ProcessSample> ReadProcesses()
    {
        var sampled = new Dictionary<int, ProcessSample>();
        using var snapshot = CreateToolhelp32Snapshot(ProcessSnapshot, 0);
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (snapshot.IsInvalid || !Process32FirstW(snapshot, ref entry))
            return sampled;

        var countersSize = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
        do
        {
            using var process = OpenProcess(QueryLimitedInformation, false, entry.Pid);
            if (process.IsInvalid || !GetProcessTimes(process, out var created, out _, out _, out _))
                continue;

            var counters = new ProcessMemoryCounters { Size = countersSize };
            if (!K32GetProcessMemoryInfo(process, ref counters, countersSize))
                continue;

            var name = Path.GetFileNameWithoutExtension(entry.Executable);
            if (string.IsNullOrEmpty(name))
                continue;

            var memory = new ProcessMemory((int)entry.Pid, name, (long)counters.PrivateWorkingSet,
                (long)counters.PrivateCommit, (long)counters.WorkingSet);
            sampled[memory.Pid] = new ProcessSample(memory, (int)entry.ParentPid, created);
        }
        while (Process32NextW(snapshot, ref entry));

        return sampled;
    }

    private static ApplicationGroup IdentifyGroup(ProcessSample process, Dictionary<int, ProcessSample> sampled, HashSet<int> ownWebView)
    {
        if (IsOwn(process, ownWebView))
            return new ApplicationGroup(AppId, "余量");

        var name = process.Memory.Name;
        if (KnownApplications.TryGetValue(name, out var knownName))
            return NamedGroup(name, knownName);

        var isWebView = IsWebView(name);
        if (HelperExecutables.Contains(name))
        {
            var ancestor = process;
            ApplicationGroup? webViewHost = null;
            for (var depth = 0; depth < MaxAncestorDepth; depth++)
            {
                if (!sampled.TryGetValue(ancestor.ParentPid, out var parent) || parent.Created > ancestor.Created ||
                    parent.Memory.Pid == ancestor.Memory.Pid || IsOwn(parent, ownWebView))
                    break;

                var parentName = parent.Memory.Name;
                if (KnownApplications.TryGetValue(parentName, out var application))
                    return NamedGroup(parentName, application);
                if (WindowsBrokers.Contains(parentName))
                    break;

                if (isWebView && !HelperExecutables.Contains(parentName))
                    webViewHost ??= NamedGroup(parentName);
                ancestor = parent;
            }

            if (webViewHost is not null)
                return webViewHost.Value;
        }

        return NamedGroup(name, isWebView ? "WebView2（未归属）" : null);
    }

    private static bool IsOwn(ProcessSample process, HashSet<int> ownWebView) =>
        process.Memory.Pid == Environment.ProcessId ||
        (IsWebView(process.Memory.Name) && ownWebView.Contains(process.Memory.Pid));

    private static bool IsWebView(string name) => name.Equals(WebViewExecutable, StringComparison.OrdinalIgnoreCase);

    private static ApplicationGroup NamedGroup(string executable, string? label = null)
    {
        var id = executable.ToLowerInvariant();
        return new ApplicationGroup("exe:" + id, label ?? id);
    }

    private readonly record struct ApplicationGroup(string Id, string Name);
    private sealed record ProcessSample(ProcessMemory Memory, int ParentPid, long Created);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Pid;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentPid;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Executable;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size;
        public uint PageFaults;
        public nuint PeakWorkingSet;
        public nuint WorkingSet;
        public nuint PeakPagedPool;
        public nuint PagedPool;
        public nuint PeakNonpagedPool;
        public nuint NonpagedPool;
        public nuint Commit;
        public nuint PeakCommit;
        public nuint PrivateCommit;
        public nuint PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, ref ProcessMemoryCounters counters, uint size);
}
