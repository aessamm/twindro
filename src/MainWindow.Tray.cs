using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Win32;
using Microsoft.Windows.AppLifecycle;
using static Twindro.L;

namespace Twindro;

/// <summary>
/// Notification area icon (plain Shell_NotifyIcon, no library), closing to the icon, starting with Windows, and
/// showing the phone screen as soon as a phone is connected.
/// </summary>
public sealed partial class MainWindow
{
    // ---- Win32
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr ExtractIconW(IntPtr inst, string file, uint index);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr LoadImageW(IntPtr inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(IntPtr menu, uint flags, UIntPtr id, string? text);
    [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hWnd, IntPtr tpm);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;
    const uint NIIF_INFO = 1;
    const uint WM_NULL = 0, WM_CONTEXTMENU = 0x7B, WM_TRAYICON = 0x8001, NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401;
    const uint MF_STRING = 0, MF_GRAYED = 1, MF_SEPARATOR = 0x800;
    const uint TPM_RIGHTBUTTON = 2, TPM_RETURNCMD = 0x100, TPM_LAYOUTRTL = 0x8000;
    const uint TrayId = 1;
    const int SM_CXSMICON = 49;

    // ---- state
    SubclassProc? _subclass;   // kept in a field so the delegate is not collected while Windows still calls it
    IntPtr _trayIcon;
    bool _trayAdded, _menuOpen, _exiting;
    uint _taskbarCreated;
    string _trayTip = "";

    bool _startWithWindows, _closeToTray, _trayTipShown, _autoShow;
    bool _startToggleSync;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _autoTimer;
    bool _autoPolling;
    HashSet<string> _readyBefore = new();
    readonly HashSet<string> _autoStarted = new();

    // =====================================================================  notification area icon

    void InitTray()
    {
        try
        {
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _subclass = TrayWndProc;
            SetWindowSubclass(_hwnd, _subclass, (UIntPtr)1, UIntPtr.Zero);
            _trayIcon = LoadTrayIcon();
            AddTrayIcon();
            AppWindow.Closing += OnAppWindowClosing;
        }
        catch (Exception ex) { Log("[tray] " + ex.Message); }
        UpdateAutoShowPolling();
    }

    IntPtr LoadTrayIcon()
    {
        int size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForWindow(_hwnd));
        IntPtr h = File.Exists(IconPath) ? LoadImageW(IntPtr.Zero, IconPath, 1, size, size, 0x10) : IntPtr.Zero; // IMAGE_ICON, LR_LOADFROMFILE
        if (h == IntPtr.Zero && Environment.ProcessPath is string exe) h = ExtractIconW(IntPtr.Zero, exe, 0);
        return h;
    }

    NOTIFYICONDATA NewData(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = TrayId, uFlags = flags,
        szTip = "", szInfo = "", szInfoTitle = "",
    };

    void AddTrayIcon()
    {
        var d = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        d.uCallbackMessage = WM_TRAYICON;
        d.hIcon = _trayIcon;
        d.szTip = TipText();
        _trayAdded = Shell_NotifyIconW(NIM_ADD, ref d);
        if (!_trayAdded) return;
        d.uVersion = 4; // version 4: the shell sends NIN_SELECT / WM_CONTEXTMENU with the click position
        Shell_NotifyIconW(NIM_SETVERSION, ref d);
    }

    string TipText()
    {
        var t = _trayTip.Length > 0 ? _trayTip : AppInfo.Name;
        return t.Length > 127 ? t[..127] : t;
    }

    /// <summary>The icon's tooltip is the same text as the status line at the bottom.</summary>
    void UpdateTrayTip(string text)
    {
        _trayTip = text;
        if (!_trayAdded) return;
        var d = NewData(NIF_TIP);
        d.szTip = TipText();
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    void ShowBalloon(string message, string? title = null)
    {
        if (!_trayAdded) return;
        var d = NewData(NIF_INFO);
        d.szInfo = message.Length > 255 ? message[..255] : message;
        var t = title ?? AppInfo.Name;
        d.szInfoTitle = t.Length > 63 ? t[..63] : t;
        d.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIconW(NIM_MODIFY, ref d);
    }

    void TrayShutdown()
    {
        RecorderShutdown();
        CloseAllPanels();
        _autoTimer?.Stop();
        if (_trayAdded)
        {
            var d = NewData(0);
            Shell_NotifyIconW(NIM_DELETE, ref d);
            _trayAdded = false;
        }
        if (_subclass != null) RemoveWindowSubclass(_hwnd, _subclass, (UIntPtr)1);
        if (_trayIcon != IntPtr.Zero) { DestroyIcon(_trayIcon); _trayIcon = IntPtr.Zero; }
    }

    IntPtr TrayWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (msg == WM_TRAYICON)
        {
            uint ev = (uint)((long)lParam & 0xFFFF);
            if (ev == NIN_SELECT || ev == NIN_KEYSELECT) ShowMainWindow();
            else if (ev == WM_CONTEXTMENU)
                ShowTrayMenu((short)((long)wParam & 0xFFFF), (short)(((long)wParam >> 16) & 0xFFFF));
            return IntPtr.Zero;
        }
        // Explorer restarted: the icon is gone and has to be added again.
        if (_taskbarCreated != 0 && msg == _taskbarCreated) AddTrayIcon();
        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    // =====================================================================  show / hide / exit

    void ShowMainWindow()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } op) op.Restore();
        AppWindow.Show();
        Activate();
        SetForegroundWindow(_hwnd);
    }

    void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        // Without a working icon the window could never be brought back, so only hide when the icon exists.
        if (_exiting || !_closeToTray || !_trayAdded) return;
        args.Cancel = true;
        AppWindow.Hide();
        if (!_trayTipShown)
        {
            _trayTipShown = true;
            SaveState();
            ShowBalloon(T("tray.tip"));
        }
    }

    void ExitApp()
    {
        _exiting = true;
        Close();
    }

    /// <summary>Twindro was started a second time (Program.cs hands it over); runs on a background thread.</summary>
    internal void OnRedirected(AppActivationArguments e)
    {
        bool quiet = false;
        try
        {
            if (e.Kind == ExtendedActivationKind.StartupTask) quiet = true;
            else if (e.Kind == ExtendedActivationKind.Launch && e.Data is Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs la
                     && la.Arguments.Contains("--tray", StringComparison.OrdinalIgnoreCase)) quiet = true;
        }
        catch { }
        if (!quiet) DispatcherQueue.TryEnqueue(ShowMainWindow);
    }

    // =====================================================================  menu

    void ShowTrayMenu(int x, int y)
    {
        if (_menuOpen) return;
        _menuOpen = true;
        uint cmd;
        var menu = CreatePopupMenu();
        try
        {
            bool ready = SelectedDevice?.Status == "device";
            bool running = IsSelectedRunning;
            AppendMenuW(menu, MF_STRING, 1, T("tray.show"));
            AppendMenuW(menu, MF_STRING | (running || ready ? 0 : MF_GRAYED), 2, T(running ? "stop" : "tray.start"));
            AppendMenuW(menu, MF_STRING | (ready ? 0 : MF_GRAYED), 3, T("tray.shot"));
            if (_wifiAddress.Length > 0) AppendMenuW(menu, MF_STRING, 4, T("tray.wifi"));
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, 5, T("tray.exit"));
            SetMenuDefaultItem(menu, 1, 0);

            // The menu closes when the user clicks elsewhere only if our window is the foreground one.
            SetForegroundWindow(_hwnd);
            cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | (Ar ? TPM_LAYOUTRTL : 0), x, y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
            _menuOpen = false;
        }
        if (cmd != 0) DispatcherQueue.TryEnqueue(() => _ = RunTrayCommandAsync(cmd));
    }

    async Task RunTrayCommandAsync(uint cmd)
    {
        switch (cmd)
        {
            case 1: ShowMainWindow(); break;
            case 2: await TrayRunAsync(() => IsSelectedRunning ? StopAsync() : StartAsync()); break;
            case 3: await TrayRunAsync(() => TakeScreenshotAsync(false)); break;
            case 4: await TrayRunAsync(() => ReconnectWifiAsync(false)); break;
            case 5: ExitApp(); break;
        }
    }

    /// <summary>
    /// Runs an action from the icon's menu. Its result normally goes to the message bar of the window, which may be
    /// hidden: problems bring the window up, good news becomes a balloon.
    /// </summary>
    async Task TrayRunAsync(Func<Task> job)
    {
        _info.IsOpen = false;
        try { await job(); }
        catch (Exception ex) { Log("[error] " + ex.Message); }
        if (AppWindow.IsVisible || !_info.IsOpen) return;
        if (_info.Severity is InfoBarSeverity.Error or InfoBarSeverity.Warning) ShowMainWindow();
        else ShowBalloon(_info.Message?.Length > 0 ? _info.Message : _info.Title, _info.Title);
    }

    // =====================================================================  start with Windows

    const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string StartupTaskId = "TwindroStartup";

    /// <summary>Whether Twindro really is set to start with Windows right now.</summary>
    async Task<bool> ReadStartWithWindowsAsync()
    {
        try
        {
            if (Updater.IsStoreManaged)
            {
                var task = await Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId);
                return task.State is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
            }
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            return key?.GetValue(AppInfo.Name) != null;
        }
        catch { return false; }
    }

    void ApplyStartToggle(ToggleSwitch sw, bool on)
    {
        if (sw.IsOn == on) return;
        _startToggleSync = true;
        try { sw.IsOn = on; } finally { _startToggleSync = false; }
    }

    /// <summary>Settings page opened: show the real state, and remember it.</summary>
    async Task SyncStartWithWindowsAsync(ToggleSwitch sw)
    {
        bool on = await ReadStartWithWindowsAsync();
        if (on != _startWithWindows) { _startWithWindows = on; SaveState(); }
        ApplyStartToggle(sw, on);
    }

    async Task SetStartWithWindowsAsync(bool want, ToggleSwitch sw)
    {
        try
        {
            if (Updater.IsStoreManaged)
            {
                var task = await Windows.ApplicationModel.StartupTask.GetAsync(StartupTaskId);
                if (want) await task.RequestEnableAsync(); else task.Disable();
            }
            else
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                // --tray: start hidden, only the notification area icon.
                if (want) key.SetValue(AppInfo.Name, $"\"{Environment.ProcessPath}\" --tray");
                else key.DeleteValue(AppInfo.Name, false);
            }
        }
        catch (Exception ex) { Log("[startup] " + ex.Message); }

        // Windows (the user or a policy) can refuse, so the final answer is what the system says now.
        bool actual = await ReadStartWithWindowsAsync();
        _startWithWindows = actual;
        SaveState();
        ApplyStartToggle(sw, actual);
        if (want && !actual) ShowInfo(InfoBarSeverity.Warning, T("set.startup.blocked"), T("set.startup.blocked.d"));
    }

    // =====================================================================  show the phone screen when a phone is connected

    /// <summary>Checks every few seconds for a newly plugged-in phone, only while the setting is on.</summary>
    void UpdateAutoShowPolling()
    {
        if (!_autoShow) { _autoTimer?.Stop(); return; }
        if (_autoTimer == null)
        {
            var t = DispatcherQueue.CreateTimer();
            t.Interval = TimeSpan.FromSeconds(3);
            t.IsRepeating = true;
            t.Tick += async (_, _) =>
            {
                if (_autoPolling || !File.Exists(_scrcpyPath)) return;
                _autoPolling = true;
                try { await RefreshDevicesAsync(quiet: true, onlyIfChanged: true); }
                finally { _autoPolling = false; }
            };
            _autoTimer = t;
        }
        _autoTimer.Start();
    }

    /// <summary>Called after every device list refresh: starts each phone that has just become ready, once per connection.</summary>
    void AutoShowCheck()
    {
        var ready = _devices.Where(d => d.Status == "device").Select(d => d.Serial).ToHashSet();
        _autoStarted.RemoveWhere(s => !ready.Contains(s)); // gone or not ready: the next connection counts again
        var fresh = ready.Where(s => !_readyBefore.Contains(s)).ToList();
        _readyBefore = ready;
        if (!_autoShow) return;
        foreach (var serial in fresh)
            if (_autoStarted.Add(serial)) AutoStartPhone(serial);
    }

    /// <summary>Starts the phone screen for one phone exactly like Start, without changing the selected phone.</summary>
    void AutoStartPhone(string serial)
    {
        if (!File.Exists(_scrcpyPath)) return;
        if (_sessions.Any(s => s.Serial == serial && !s.IsApp && Alive(s.Proc))) return;
        var chosen = _serial;
        List<string> args;
        string? recordPath;
        string key;
        _serial = serial; // BuildArgs and SelectedKey work on the selected phone
        try { args = BuildArgs(out recordPath); key = SelectedKey(); }
        finally { _serial = chosen; }
        Launch(_scrcpyPath, args, track: true, recordPath, key, serial);
    }
}
