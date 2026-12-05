using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GXBRIEL.VPN.Windows.Diagnostics;

/// <summary>
/// Provides native Windows memory optimization and working set trimming
/// when the application is minimized or idling in the system tray.
/// </summary>
public static class WindowsMemoryOptimizer
{
    [DllImport("psapi.dll")]
    private static extern int EmptyWorkingSet(IntPtr hwProc);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    private static int _trimPending;

    /// <summary>
    /// Flushes unneeded working set pages to the operating system off the UI thread.
    /// Safe to invoke from WPF minimize/hide handlers without risking UI dispatcher deadlocks.
    /// </summary>
    public static void TrimWorkingSet()
    {
        if (Interlocked.Exchange(ref _trimPending, 1) == 1)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);

                if (OperatingSystem.IsWindows())
                {
                    var handle = Process.GetCurrentProcess().Handle;
                    SetProcessWorkingSetSize(handle, (IntPtr)(-1), (IntPtr)(-1));
                    EmptyWorkingSet(handle);
                }
            }
            catch
            {
                // Best effort fallback
            }
            finally
            {
                Interlocked.Exchange(ref _trimPending, 0);
            }
        });
    }
}
