using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Twindro;

/// <summary>
/// Own entry point (DISABLE_XAML_GENERATED_MAIN) so that starting Twindro a second time brings the running window
/// forward instead of opening another copy.
/// </summary>
public static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateEventW(IntPtr attrs, bool manual, bool initial, string? name);
    [DllImport("kernel32.dll")] static extern bool SetEvent(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("ole32.dll")] static extern uint CoWaitForMultipleObjects(uint flags, uint timeout, uint count, IntPtr[] handles, out uint index);

    [STAThread]
    static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (HandedOverToRunningCopy()) return 0;

        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
        return 0;
    }

    /// <summary>True when another copy already runs: it has been told to show its window and this process should end.</summary>
    static bool HandedOverToRunningCopy()
    {
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            var key = AppInstance.FindOrRegisterForKey("Twindro");
            if (key.IsCurrent)
            {
                key.Activated += App.OnRedirectedActivation;
                return false;
            }
            // The redirect must not block this STA thread, so run it elsewhere and pump COM messages while waiting.
            var done = CreateEventW(IntPtr.Zero, true, false, null);
            Task.Run(async () =>
            {
                try { await key.RedirectActivationToAsync(activation); }
                catch { }
                finally { SetEvent(done); }
            });
            CoWaitForMultipleObjects(0, 0xFFFFFFFF, 1, new[] { done }, out _);
            CloseHandle(done);
            return true;
        }
        catch
        {
            return false; // if the hand-over machinery fails, just run as a normal copy
        }
    }
}
