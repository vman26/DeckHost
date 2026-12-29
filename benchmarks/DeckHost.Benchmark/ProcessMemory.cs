using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DeckHost.Benchmark;

/// <summary>
/// The memory a process takes. Windows and Linux: the working set. macOS: the physical footprint (Activity Monitor's
/// Memory column), because the working set there also counts system libraries and file pages that macOS shares between
/// apps and drops when it likes: the same DeckHost measured 221 to 308 MB, and owned about 218 MB.
/// </summary>
internal static partial class ProcessMemory
{
    private const int RusageInfoV0 = 0;

    /// <exception cref="InvalidOperationException">The process ended.</exception>
    /// <exception cref="Win32Exception">The system doesn't tell; on macOS also when the process ended.</exception>
    public static long BytesOf(Process process)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return process.WorkingSet64;
        }

        return ProcPidRusage(process.Id, RusageInfoV0, out var usage) == 0
            ? (long)usage.PhysicalFootprint
            : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [LibraryImport("libproc", EntryPoint = "proc_pid_rusage", SetLastError = true)]
    private static partial int ProcPidRusage(int processId, int flavor, out RusageInfo usage);

    /// <summary><c>rusage_info_v0</c> from macOS's <c>sys/resource.h</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RusageInfo
    {
        public ulong Uuid1;
        public ulong Uuid2;
        public ulong UserTime;
        public ulong SystemTime;
        public ulong PackageIdleWakeUps;
        public ulong InterruptWakeUps;
        public ulong PageIns;
        public ulong WiredSize;
        public ulong ResidentSize;
        public ulong PhysicalFootprint;
        public ulong StartTime;
        public ulong ExitTime;
    }
}
