using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SystemSpace;

internal static class MemoryStatus
{
    private static readonly Lazy<MemoryCounters?> Counters = new(MemoryCounters.TryCreate);

    public static (long Total, long Available)? Read()
    {
        var state = new Memory
        {
            Length = (uint)Marshal.SizeOf<Memory>(),
        };
        return GlobalMemoryStatusEx(ref state) ? ((long)state.TotalPhysical, (long)state.AvailablePhysical) : null;
    }

    public static long? Available() => Read()?.Available;

    internal static object Snapshot(long totalBytes, long availableBytes)
    {
        var counters = Counters.Value?.Read();
        var performance = ReadCommit();
        return new
        {
            totalBytes,
            availableBytes = counters?.Available is { } available && available <= totalBytes ? available : availableBytes,
            standbyBytes = counters?.Standby,
            freeBytes = counters?.Free,
            commitBytes = performance?.Used,
            commitLimitBytes = performance?.Limit,
            pagesInPerSecond = counters?.PagesInPerSecond,
        };
    }

    private static (long Used, long Limit)? ReadCommit()
    {
        var information = new PerformanceInformation { Size = (uint)Marshal.SizeOf<PerformanceInformation>() };
        if (!GetPerformanceInfo(ref information, information.Size) || information.CommitLimit == 0 || information.PageSize == 0)
            return null;
        return ((long)information.CommitTotal * (long)information.PageSize, (long)information.CommitLimit * (long)information.PageSize);
    }

    // The PDH query remains open so the page-in rate can compare consecutive samples.
    private sealed class MemoryCounters
    {
        private const uint LargeValue = 0x00000400;
        private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(500);
        private readonly SafeQueryHandle query;
        private readonly nint available;
        private readonly nint standbyReserve;
        private readonly nint standbyNormal;
        private readonly nint standbyCore;
        private readonly nint free;
        private readonly nint pagesIn;
        private readonly object gate = new();
        private long lastSample;
        private CounterReading? cached;

        private MemoryCounters(SafeQueryHandle query)
        {
            this.query = query;
            available = AddCounter("Available Bytes");
            standbyReserve = AddCounter("Standby Cache Reserve Bytes");
            standbyNormal = AddCounter("Standby Cache Normal Priority Bytes");
            standbyCore = AddCounter("Standby Cache Core Bytes");
            free = AddCounter("Free & Zero Page List Bytes");
            pagesIn = AddCounter("Pages Input/sec");
        }

        public static MemoryCounters? TryCreate()
        {
            var status = PdhOpenQueryW(null, 0, out var query);
            if (status == 0 && !query.IsInvalid)
                return new MemoryCounters(query);
            query.Dispose();
            return null;
        }

        public CounterReading? Read()
        {
            lock (gate)
            {
                var now = Stopwatch.GetTimestamp();
                if (lastSample != 0 && Stopwatch.GetElapsedTime(lastSample, now) < MinInterval)
                    return cached;

                lastSample = now;
                if (PdhCollectQueryData(query) != 0)
                    return cached = null;

                var reserve = ReadCounter(standbyReserve);
                var normal = ReadCounter(standbyNormal);
                var core = ReadCounter(standbyCore);
                return cached = new CounterReading(
                    ReadCounter(available), reserve + normal + core, ReadCounter(free), ReadCounter(pagesIn));
            }
        }

        private nint AddCounter(string name) =>
            PdhAddEnglishCounterW(query, @"\Memory\" + name, 0, out var counter) == 0 ? counter : 0;

        private static long? ReadCounter(nint counter) =>
            counter != 0 && PdhGetFormattedCounterValue(counter, LargeValue, 0, out var value) == 0 &&
            value.Status is 0 or 1 && value.Value >= 0
                ? value.Value
                : null;
    }

    private sealed record CounterReading(long? Available, long? Standby, long? Free, long? PagesInPerSecond);

    private sealed class SafeQueryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeQueryHandle() : base(ownsHandle: true) { }
        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Memory
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FormattedCounterValue
    {
        public uint Status;
        public long Value;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref Memory state);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(ref PerformanceInformation information, uint size);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? dataSource, nuint userData, out SafeQueryHandle query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(SafeQueryHandle query, string path, nuint userData, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(SafeQueryHandle query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, nint type, out FormattedCounterValue value);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}
