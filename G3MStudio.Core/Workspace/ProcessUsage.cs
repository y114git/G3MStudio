using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace G3MStudio.Core.Workspace;

public readonly partial record struct ProcessUsage(long Timestamp, TimeSpan Cpu)
{
    public static ProcessUsage Now => new(Stopwatch.GetTimestamp(), Environment.CpuUsage.TotalTime);

    public double PercentSince(ProcessUsage previous, int processors)
    {
        var elapsed = Stopwatch.GetElapsedTime(previous.Timestamp, Timestamp);
        return elapsed > TimeSpan.Zero ? Math.Max(0, (Cpu - previous.Cpu) / elapsed * 100 / processors) : 0;
    }

    public static long MemoryBytes()
    {
        if (OperatingSystem.IsWindows())
        {
            var size = 8 + 11 * IntPtr.Size;
            // PROCESS_MEMORY_COUNTERS_EX2 starts with two DWORDs and nine SIZE_Ts before PrivateWorkingSetSize.
            Span<nuint> counters = stackalloc nuint[size / IntPtr.Size];
            if (ReadCounters(-1, ref MemoryMarshal.GetReference(counters), size) && counters[^2] > 0) return (long)counters[^2];
        }
        else if (OperatingSystem.IsMacOS())
        {
            // rusage_info_v0: the UUID takes the first two slots, ri_phys_footprint is at byte 72.
            Span<long> usage = stackalloc long[12];
            if (ReadUsage(Environment.ProcessId, 0, ref MemoryMarshal.GetReference(usage)) == 0) return usage[9];
        }
        else if (OperatingSystem.IsLinux())
        {
            try
            {
                foreach (var line in File.ReadLines("/proc/self/smaps_rollup"))
                    if (line.StartsWith("Pss:", StringComparison.Ordinal) && long.TryParse(line.AsSpan(4, line.Length - 6), CultureInfo.InvariantCulture, out var kb)) return kb * 1024;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Older kernels and restricted proc mounts may only expose the resident set.
            }
        }
        return Environment.WorkingSet;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadCounters(nint process, ref nuint counters, int size);

    [LibraryImport("/usr/lib/libproc.dylib", EntryPoint = "proc_pid_rusage")]
    private static partial int ReadUsage(int pid, int flavor, ref long usage);
}
