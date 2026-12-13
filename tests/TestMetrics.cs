using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aibell.Audio;

/// <summary>Per-thread CPU timing and steady-state allocation helpers shared by the test projects.</summary>
internal static class TestMetrics
{
    private const int ClockThreadCpuTimeId = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        public long Seconds;
        public long Nanoseconds;
    }

#pragma warning disable SYSLIB1054
    [DllImport("libc", EntryPoint = "clock_gettime")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int ClockGetTime(int clockId, out Timespec tp);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentThread();

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);
#pragma warning restore SYSLIB1054

    /// <summary>
    /// CPU seconds spent executing on the current OS thread (unaffected by sibling threads or OS scheduler preemption across parallel test hosts).
    /// </summary>
    public static double ThreadCpuSeconds()
    {
        if (OperatingSystem.IsLinux() && ClockGetTime(ClockThreadCpuTimeId, out Timespec tp) == 0)
        {
            return tp.Seconds + tp.Nanoseconds * 1e-9;
        }
        if (OperatingSystem.IsWindows() && GetThreadTimes(GetCurrentThread(), out _, out _, out _, out long user))
        {
            return user * 1e-7;
        }
        return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    }
}
