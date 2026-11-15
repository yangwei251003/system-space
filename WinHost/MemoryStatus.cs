using System.Runtime.InteropServices;

namespace SystemSpace;

internal static class MemoryStatus
{
    public static (long Total, long Available)? Read()
    {
        var state = new Memory
        {
            Length = (uint)Marshal.SizeOf<Memory>(),
        };
        return GlobalMemoryStatusEx(ref state) ? ((long)state.TotalPhysical, (long)state.AvailablePhysical) : null;
    }

    public static long? Available() => Read()?.Available;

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

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref Memory state);
}
