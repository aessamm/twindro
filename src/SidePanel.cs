using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;
using WinRT;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;
using Windows.Graphics;

namespace Twindro;

/// <summary>
/// A slim borderless toolbar that sticks to the right of one scrcpy window and follows it (move, minimise, hide,
/// fullscreen, close). It never takes focus, so clicking it leaves the phone window active.
/// </summary>
sealed class SidePanel : Window
{
    const double PanelWidth = 52, Gap = 6, MinHeight = 200, Pad = 6;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h, int index);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int index, IntPtr value);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

    readonly IntPtr _hwnd, _target;
    readonly Grid _root = new() { Padding = new Thickness(Pad) };
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden /* scrolls with the wheel; a bar would cover the icons */, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    readonly List<IntPtr> _hooks = new();
    readonly WinEventProc _proc; // kept in a field so the delegate is not collected while Windows still calls it
    FrameworkElement? _content;
    RectInt32 _last;
    MicaController? _mica;
    readonly SystemBackdropConfiguration _backdrop = new() { IsInputActive = true }; // the panel is never active: keep the active look
    bool _busy, _closed;

    /// <summary>Whatever the owner wants to keep with this panel (its recorder buttons).</summary>
    public object? Ui { get; set; }

    public SidePanel(IntPtr target, uint pid, ElementTheme theme, FrameworkElement content, bool rtl)
    {
        _target = target;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (AppWindow.Presenter is OverlappedPresenter op)
        {
            op.SetBorderAndTitleBar(false, false);
            op.IsResizable = op.IsMaximizable = op.IsMinimizable = false;
        }
        AppWindow.IsShownInSwitchers = false;
        SetWindowLongPtrW(_hwnd, GWL_EXSTYLE, (IntPtr)(((long)GetWindowLongPtrW(_hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~0x100L /* WS_EX_WINDOWEDGE */));
        // The presenter leaves WS_DLGFRAME on, which Windows draws as a light border around the panel.
        SetWindowLongPtrW(_hwnd, -16 /* GWL_STYLE */, (IntPtr)((long)GetWindowLongPtrW(_hwnd, -16) & ~0x00C00000L /* WS_CAPTION = WS_BORDER | WS_DLGFRAME */));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | 0x0004 /* NOZORDER */ | 0x0020 /* FRAMECHANGED */);
        int round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(_hwnd, 33, ref round, sizeof(int));
        int noBorder = unchecked((int)0xFFFFFFFE); // DWMWA_COLOR_NONE
        DwmSetWindowAttribute(_hwnd, 34 /* DWMWA_BORDER_COLOR */, ref noBorder, sizeof(int));
        if (MicaController.IsSupported()) // same material as the main window
        {
            _mica = new MicaController();
            _mica.AddSystemBackdropTarget(this.As<Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>());
            _mica.SetSystemBackdropConfiguration(_backdrop);
        }

        _root.Children.Add(_scroll);
        Content = _root;
        SetTheme(theme);
        SetContent(content, rtl);

        _proc = OnWinEvent;
        foreach (var (min, max) in new (uint, uint)[] { (3, 3), (0x16, 0x17), (0x8002, 0x8003), (0x800B, 0x800B) })
        {
            var h = SetWinEventHook(min, max, IntPtr.Zero, _proc, pid, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
            if (h != IntPtr.Zero) _hooks.Add(h);
        }
        Closed += (_, _) =>
        {
            _closed = true;
            _mica?.Dispose();
            foreach (var h in _hooks) UnhookWinEvent(h);
        };
        Reposition(true);
    }

    public void SetTheme(ElementTheme theme)
    {
        _root.RequestedTheme = theme;
        _backdrop.Theme = theme switch { ElementTheme.Dark => SystemBackdropTheme.Dark, ElementTheme.Light => SystemBackdropTheme.Light, _ => SystemBackdropTheme.Default };
    }

    public void SetContent(FrameworkElement content, bool rtl)
    {
        _root.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        _scroll.Content = _content = content;
        Reposition(false);
    }

    /// <summary>The content changed size (the recording timer appeared): fit the panel again.</summary>
    public void Relayout() => Reposition(false);

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != _target || idObject != 0) return; // OBJID_WINDOW only: the window itself, not its children or the cursor
        Reposition(ev is 3 or 0x17 or 0x8002); // foreground, un-minimise, show: raise the panel with the phone window
    }

    void Reposition(bool raise)
    {
        if (_busy || _closed) return;
        _busy = true;
        try
        {
            if (!IsWindow(_target)) { Close(); return; }
            var mon = MonitorFromWindow(_target, 2 /* MONITOR_DEFAULTTONEAREST */);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (IsIconic(_target) || !IsWindowVisible(_target) || !GetMonitorInfoW(mon, ref mi)
                || (DwmGetWindowAttribute(_target, 9 /* EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<RECT>()) != 0 && !GetWindowRect(_target, out r)))
            {
                AppWindow.Hide();
                return;
            }
            var m = mi.rcMonitor;
            if (r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom) { AppWindow.Hide(); return; } // fullscreen

            double scale = GetDpiForWindow(_hwnd) / 96.0;
            int w = (int)(PanelWidth * scale), gap = (int)(Gap * scale), work = mi.rcWork.Bottom - mi.rcWork.Top;
            double want = 0;
            if (_content != null)
            {
                _content.Measure(new Size(PanelWidth - 2 * Pad, double.PositiveInfinity));
                want = (_content.DesiredSize.Height + 2 * Pad) * scale;
            }
            int h = (int)Math.Max(Math.Min(MinHeight * scale, work), Math.Min(want, work));
            int x = r.Right + gap;
            if (x + w > mi.rcWork.Right) x = r.Left - gap - w; // no room on the right: use the left side
            int y = Math.Min(r.Top, mi.rcWork.Bottom - h);
            var rect = new RectInt32(x, y, w, h);

            bool wasHidden = !AppWindow.IsVisible;
            if (wasHidden) { AppWindow.Show(false); raise = true; }
            if (!rect.Equals(_last)) { _last = rect; AppWindow.MoveAndResize(rect); }
            if (!raise) return;
            // The target is in front: panel on top. Otherwise the phone window goes right under the panel.
            if (GetForegroundWindow() == _target)
            {
                // A plain HWND_TOP is refused while another process is in front; topmost and back is not.
                SetWindowPos(_hwnd, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                SetWindowPos(_hwnd, new IntPtr(-2) /* HWND_NOTOPMOST */, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            else SetWindowPos(_target, _hwnd, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        finally { _busy = false; }
    }
}
