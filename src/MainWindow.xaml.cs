using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage.Pickers;
using static Twindro.L;

namespace Twindro;

public sealed partial class MainWindow : Window
{
    sealed record DeviceItem(string Serial, string Name, string Status);

    sealed class Saved
    {
        public string? Serial { get; set; }
        public string? WifiAddress { get; set; }
        public string? Lang { get; set; }
        public string? Theme { get; set; }
        public string? CustomScrcpyPath { get; set; }
        public bool AutoCheckUpdates { get; set; } = true;
        public bool SetupSeen { get; set; }
        public bool StartWithWindows { get; set; }
        public bool CloseToTray { get; set; }
        public bool TrayTipShown { get; set; }
        public bool AutoShow { get; set; }
        public DateTime LastUpdateCheck { get; set; }
        public List<string> Pinned { get; set; } = new();
        public List<PinnedApp> PinnedApps { get; set; } = new();
        public Dictionary<string, string> Opts { get; set; } = new();
        public string? PhoneKey { get; set; }  // whose options Opts currently holds
        public Dictionary<string, Dictionary<string, string>> PhoneOpts { get; set; } = new();  // hardware serial -> that phone's options
        public string? FilesSort { get; set; }        // Phone files: name / date / type / size
        public bool FilesSortDesc { get; set; }
        public string? FilesView { get; set; }        // details / icons
        public bool? FilesDetailsPane { get; set; }   // null = automatic (shown when the window is wide)
        public bool FilesHidden { get; set; }
        public bool? PanelOn { get; set; }            // side panel next to the phone window; null = on
        public List<string>? PanelHidden { get; set; } // ids of the built-in panel buttons that are turned off
        public List<PinnedApp>? PanelApps { get; set; } // app shortcuts on the panel
    }

    const string AutoRecord = "@record"; // Home's "Record a video" switch: file name is generated at start

    static readonly string StateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), SettingsFolder, "state.json");

    const string SettingsFolder = "Twindro";
    const string OldSettingsFolder = "ScrcpyGui"; // pre-rename settings folder, only read by MigrateOldState()

    /// <summary>One-time: copy state.json from the old settings folder when the new one has none. Never throws.</summary>
    static void MigrateOldState()
    {
        try
        {
            if (File.Exists(StateFile)) return;
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var old = Path.Combine(appData, OldSettingsFolder, "state.json");
            if (!File.Exists(old)) return;
            Directory.CreateDirectory(Path.Combine(appData, SettingsFolder));
            File.Copy(old, StateFile, overwrite: false);
        }
        catch { /* a failed migration must never stop the app */ }
    }

    const string DownloadUrl = "https://github.com/Genymobile/scrcpy/releases/latest";
    const string ProjectUrl = "https://github.com/Genymobile/scrcpy";
    static string IconPath => Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
    static string IconPngPath => Path.Combine(AppContext.BaseDirectory, "Assets", "app.png");

    /// <summary>The sharp PNG when present (the .ico decodes to its smallest frame and looks blurry), else the .ico, else null.</summary>
    static string? ImageIconPath => File.Exists(IconPngPath) ? IconPngPath : File.Exists(IconPath) ? IconPath : null;

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);

    // ---- state
    readonly Dictionary<string, string> _s = new();
    string _lang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? "ar" : "en";
    string _theme = "system";
    string _scrcpyPath = "";  // the copy in use: the user's own choice if set, otherwise the bundled one
    string _customPath = "";  // set only when the user picks another scrcpy in Settings
    readonly List<string> _pinned = new(); // option flags the user pinned to Home
    string _serial = "";
    string _phoneKey = "";    // hardware serial of the phone whose options _s holds ("" = not known yet)
    readonly Dictionary<string, Dictionary<string, string>> _phoneOpts = new(); // per-phone option values
    List<DeviceItem> _devices = new();
    readonly List<Session> _sessions = new();
    readonly HashSet<Process> _stopping = new();
    readonly StringBuilder _log = new();
    int _logPending;
    string _page = "home";
    readonly IntPtr _hwnd;

    // ---- live UI (recreated by BuildUi / ShowPage)
    NavigationView _nav = null!;
    ScrollViewer _host = null!;
    InfoBar _info = null!;
    Button _startBtn = null!;
    TextBlock _statusText = null!;
    readonly Dictionary<string, NavigationViewItem> _items = new();
    readonly Dictionary<string, TextBlock> _catCounts = new();
    TextBlock? _cmdText, _logText, _activeText;
    ScrollViewer? _logScroll;

    public MainWindow()
    {
        InitializeComponent();
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = AppInfo.Name;
        ExtendsContentIntoTitleBar = true;

        MigrateOldState();
        LoadState();
        _scrcpyPath = File.Exists(_customPath) ? _customPath : FindScrcpy() ?? "";
        try { AppWindow.SetIcon(IconPath); } catch { /* a missing icon file must not stop the app */ }

        var scale = GetDpiForWindow(_hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(1080 * scale), (int)(800 * scale)));

        Root.ActualThemeChanged += (_, _) => UpdateCaptionColors();
        BuildUi();
        ApplyTheme();

        Closed += (_, _) => { SaveState(); TrayShutdown(); };
        InitTray();
        _ = InitialRefreshAsync();
        _ = SilentUpdateCheckAsync();
    }

    // =====================================================================  shell

    void BuildUi()
    {
        Ar = _lang == "ar";
        Root.Children.Clear();
        Root.RowDefinitions.Clear();
        Root.FlowDirection = Ar ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Title bar. Kept left-to-right: the window's caption buttons always sit on the right.
        var titleBar = new Grid { FlowDirection = FlowDirection.LeftToRight };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (ImageIconPath is string titleIcon)
            titleRow.Children.Add(new Image { Source = new BitmapImage(new Uri(titleIcon)) { DecodePixelWidth = 40 }, Width = 18, Height = 18 });
        titleRow.Children.Add(new TextBlock { Text = AppInfo.Name, Style = St("CaptionTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        titleBar.Children.Add(titleRow);
        Root.Children.Add(titleBar);
        SetTitleBar(titleBar);

        // Navigation
        _items.Clear();
        _nav = new NavigationView
        {
            IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed,
            IsSettingsVisible = true,
            PaneDisplayMode = NavigationViewPaneDisplayMode.Auto,
            OpenPaneLength = 230,
            CompactModeThresholdWidth = 0,
            ExpandedModeThresholdWidth = 860,
            IsTitleBarAutoPaddingEnabled = false,
        };
        _nav.MenuItems.Add(NavItem("home", ""));
        _nav.MenuItems.Add(NavItem("apps", ""));
        _nav.MenuItems.Add(NavItem("files", ""));
        _nav.MenuItems.Add(NavItem("all", ""));
        _nav.FooterMenuItems.Add(NavItem("setup", ""));
        _nav.FooterMenuItems.Add(NavItem("keys", ""));
        _nav.FooterMenuItems.Add(NavItem("log", ""));
        _nav.FooterMenuItems.Add(NavItem("about", ""));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_items["about"], "AboutItem");
        _host = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _nav.Content = _host;
        _host.SizeChanged += (_, _) => FitPageWidth();
        _nav.Loaded += (_, _) =>
        {
            if (_nav.SettingsItem is NavigationViewItem si)
            {
                si.Content = T("nav.settings");
                if (_page == "settings") _nav.SelectedItem = si;
            }
        };
        if (_items.TryGetValue(_page, out var current)) _nav.SelectedItem = current;
        _nav.SelectionChanged += (_, e) =>
        {
            var tag = e.IsSettingsSelected ? "settings" : (e.SelectedItem as NavigationViewItem)?.Tag as string;
            if (tag != null && tag != _page) ShowPage(tag);
        };
        Grid.SetRow(_nav, 1);
        Root.Children.Add(_nav);

        // Messages
        _info = new InfoBar { IsOpen = false, IsClosable = true, Margin = new Thickness(24, 0, 24, 8) };
        Grid.SetRow(_info, 2);
        Root.Children.Add(_info);

        // Bottom bar: device status + the one big button
        var bar = new Grid { ColumnSpacing = 12 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(new FontIcon { Glyph = "", FontSize = 18, VerticalAlignment = VerticalAlignment.Center });
        _statusText = new TextBlock { Style = St("BodyTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(_statusText, 1);
        bar.Children.Add(_statusText);
        _startBtn = new Button { MinWidth = 170, Height = 40 };
        _startBtn.Click += async (_, _) =>
        {
            if (IsSelectedRunning) await StopAsync(); else await StartAsync();
        };
        Grid.SetColumn(_startBtn, 2);
        bar.Children.Add(_startBtn);
        var barBorder = new Border { Style = St("BottomBar"), Child = bar };
        Grid.SetRow(barBorder, 3);
        Root.Children.Add(barBorder);

        UpdateRunState();
        ShowPage(_page);
    }

    NavigationViewItem NavItem(string tag, string glyph)
    {
        var item = new NavigationViewItem { Content = T("nav." + tag), Tag = tag, Icon = new FontIcon { Glyph = glyph } };
        _items[tag] = item;
        return item;
    }

    void Go(string tag)
    {
        if (tag == "settings") _nav.SelectedItem = _nav.SettingsItem;
        else _nav.SelectedItem = _items[tag];
    }

    void ShowPage(string tag)
    {
        _page = tag;
        _cmdText = _logText = _activeText = null;
        _logScroll = null;
        _catCounts.Clear();
        _host.Content = tag switch
        {
            "apps" => AppsPage(),
            "files" => FilesPage(),
            "all" => AllPage(),
            "log" => LogPage(),
            "about" => AboutPage(),
            "setup" => SetupPage(),
            "keys" => ShortcutsPage(),
            "settings" => SettingsPage(),
            _ => HomePage(),
        };
        // Phone files fills the whole area and scrolls inside itself.
        _host.VerticalScrollBarVisibility = tag == "files" ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _host.ChangeView(null, 0, null, true);
        FitPageWidth();
        RefreshDerived();
    }

    // The scroll area lays a page out at the width the page asks for. A page with only short
    // text asks for little and then spills out to the right, so give every page the full width (up to its MaxWidth).
    void FitPageWidth()
    {
        if (_host.Content is not FrameworkElement page || _host.ActualWidth <= 0) return;
        if (page.Tag is "fill")
        {
            // A page that fills the area (no page scroll) gets the exact size of the area.
            page.Width = _host.ActualWidth;
            if (_host.ActualHeight > 0) page.Height = _host.ActualHeight;
            return;
        }
        page.Width = Math.Min(page.MaxWidth, _host.ActualWidth);
    }

    void ApplyTheme()
    {
        Root.RequestedTheme = _theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        foreach (var w in _panels.Values) w.SetTheme(Root.RequestedTheme);
        UpdateCaptionColors();
    }

    void UpdateCaptionColors()
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        var fg = dark ? Colors.White : Colors.Black;
        var tb = AppWindow.TitleBar;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = fg;
        tb.ButtonHoverForegroundColor = fg;
        tb.ButtonPressedForegroundColor = fg;
        tb.ButtonHoverBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x33, 255, 255, 255) : Windows.UI.Color.FromArgb(0x22, 0, 0, 0);
        tb.ButtonPressedBackgroundColor = dark ? Windows.UI.Color.FromArgb(0x22, 255, 255, 255) : Windows.UI.Color.FromArgb(0x33, 0, 0, 0);
    }

    void ShowInfo(InfoBarSeverity severity, string title, string message, string? actionText = null, Action? action = null)
    {
        _info.Severity = severity;
        _info.Title = title;
        _info.Message = message;
        if (actionText != null && action != null)
        {
            var b = new Button { Content = actionText };
            b.Click += (_, _) => { _info.IsOpen = false; action(); };
            _info.ActionButton = b;
        }
        else _info.ActionButton = null;
        _info.IsOpen = true;
    }

    // =====================================================================  small UI helpers

    static Style St(string key) => (Style)Application.Current.Resources[key];

    static TextBlock Tx(string text, string style) => new() { Text = text, Style = St(style), TextWrapping = TextWrapping.Wrap };

    static StackPanel PagePanel(string title, string? sub)
    {
        var p = new StackPanel { Spacing = 8, Padding = new Thickness(32, 20, 32, 32), MaxWidth = 920 };
        p.Children.Add(Tx(title, "TitleTextBlockStyle"));
        if (sub != null)
        {
            var s = Tx(sub, "SecondaryBody");
            s.Margin = new Thickness(0, 0, 0, 10);
            p.Children.Add(s);
        }
        return p;
    }

    static TextBlock Section(string text)
    {
        var t = Tx(text, "BodyStrongTextBlockStyle");
        t.Margin = new Thickness(2, 16, 0, 2);
        return t;
    }

    static Border Card(string? glyph, string title, string? desc, FrameworkElement? control, string? flag = null)
    {
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph != null)
            g.Children.Add(new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        texts.Children.Add(Tx(title, "BodyTextBlockStyle"));
        if (!string.IsNullOrEmpty(desc)) texts.Children.Add(Tx(desc, "Secondary"));
        if (flag != null)
            texts.Children.Add(new TextBlock { Text = "--" + flag, Style = St("FlagText"), FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Left });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        if (control != null)
        {
            control.VerticalAlignment = VerticalAlignment.Center;
            // Screen readers announce the card's title for its switch or list, unless the caller already named it.
            if (string.IsNullOrEmpty(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(control)))
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, title);
            Grid.SetColumn(control, 2);
            g.Children.Add(control);
        }
        return new Border { Style = St("Card"), Child = g };
    }

    static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
        t.Toggled += (_, _) => changed(t.IsOn);
        return t;
    }

    static Button IconButton(string glyph, string text)
    {
        // Icon + text that is trimmed with "…" (not cut hard) when the button is too narrow.
        var g = new Grid { ColumnSpacing = 8 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new FontIcon { Glyph = glyph, FontSize = 14 });
        var tb = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);
        return new Button { Content = g };
    }

    /// <summary>Re-places the grid's children into 1, 2 or more equal columns whenever its width changes.</summary>
    static void MakeResponsiveGrid(Grid grid, Func<double, int> columnsFor)
    {
        int current = -1;
        void Layout(double width)
        {
            int cols = Math.Max(1, columnsFor(width));
            if (cols == current) return;
            current = cols;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int c = 0; c < cols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int rows = (grid.Children.Count + cols - 1) / cols;
            for (int r = 0; r < rows; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < grid.Children.Count; i++)
            {
                var el = (FrameworkElement)grid.Children[i];
                Grid.SetColumn(el, i % cols);
                Grid.SetRow(el, i / cols);
            }
        }
        grid.SizeChanged += (_, e) => Layout(e.NewSize.Width);
        Layout(double.PositiveInfinity);
    }

    // =====================================================================  state

    string S(string key) => _s.TryGetValue(key, out var v) ? v : "";

    void Put(string key, string value)
    {
        if (value.Length == 0) _s.Remove(key); else _s[key] = value;
    }

    void Set(string key, string value)
    {
        Put(key, value);
        Changed();
    }

    void Changed()
    {
        SaveState();
        RefreshDerived();
    }

    static string? ToArg(Opt o, string state) => o.Kind switch
    {
        Kind.Flag => state == "1" ? "--" + o.Flag : null,
        Kind.OptValue => !state.StartsWith('1') ? null : state.Length > 2 ? $"--{o.Flag}={state[2..]}" : "--" + o.Flag,
        _ => state.Length > 0 ? $"--{o.Flag}={state}" : null,
    };

    List<string> BuildArgs(out string? recordPath)
    {
        recordPath = null;
        var args = new List<string>();
        var key = SelectedKey();
        if (key.Length > 0) args.Add("--serial=" + key);
        // Tell the phone windows apart unless the user chose a title.
        if (S("window-title").Length == 0 && SelectedDevice is { } sel) args.Add("--window-title=Twindro - Device: " + sel.Name + (IsWifiSerial(sel.Serial) ? " (Wi-Fi)" : " (USB)"));
        foreach (var o in Options.All)
        {
            var a = ToArg(o, S(o.Flag));
            if (a != null) args.Add(a);
        }
        if (S("record").Length > 0) recordPath = S("record");
        else if (S(AutoRecord) == "1")
        {
            var ext = S("no-video") == "1" ? ".mka" : ".mp4";
            recordPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "Twindro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ext);
            args.Add("--record=" + recordPath);
        }
        return args;
    }

    static string Quote(string a) => a.Any(ch => char.IsWhiteSpace(ch) || ch == '"') ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    int ActiveCount() => Options.All.Count(o => ToArg(o, S(o.Flag)) != null) + (S(AutoRecord) == "1" && S("record").Length == 0 ? 1 : 0);

    /// <summary>Refreshes the bits of the visible page that are computed from the options.</summary>
    void RefreshDerived()
    {
        if (_cmdText != null) _cmdText.Text = "scrcpy " + string.Join(" ", BuildArgs(out _).Select(Quote));
        if (_activeText != null)
        {
            int n = ActiveCount();
            _activeText.Text = n > 0 ? $"{n} {T("home.active")}" : "";
        }
        foreach (var (cat, text) in _catCounts)
        {
            int n = Options.All.Count(o => o.Cat == cat && ToArg(o, S(o.Flag)) != null);
            text.Text = n > 0 ? $"{n} {T("all.on")}" : "";
        }
    }

    void LoadState()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var s = JsonSerializer.Deserialize<Saved>(File.ReadAllText(StateFile));
            if (s == null) return;
            _setupSeen = s.SetupSeen;
            _startWithWindows = s.StartWithWindows;
            _closeToTray = s.CloseToTray;
            _trayTipShown = s.TrayTipShown;
            _autoShow = s.AutoShow;
            _customPath = s.CustomScrcpyPath ?? "";
            _autoCheck = s.AutoCheckUpdates;
            _lastUpdateCheck = s.LastUpdateCheck.Kind == DateTimeKind.Local ? s.LastUpdateCheck.ToUniversalTime() : s.LastUpdateCheck;
            _pinned.AddRange(s.Pinned.Where(f => Options.All.Any(o => o.Flag == f)).Distinct());
            _pinnedApps.AddRange(s.PinnedApps.Where(a => !string.IsNullOrEmpty(a.Package)).DistinctBy(a => a.Package));
            _serial = s.Serial ?? "";
            _wifiAddress = s.WifiAddress ?? "";
            if (s.Lang is "ar" or "en") _lang = s.Lang;
            if (s.Theme is "light" or "dark" or "system") _theme = s.Theme;
            foreach (var (k, v) in s.Opts) _s[k] = v;
            _phoneKey = s.PhoneKey ?? "";
            foreach (var (k, v) in s.PhoneOpts ?? new()) _phoneOpts[k] = new(v);
            _filesSort = s.FilesSort is "date" or "type" or "size" ? s.FilesSort : "name";
            _filesSortDesc = s.FilesSortDesc;
            _filesView = s.FilesView == "icons" ? "icons" : "details";
            _filesPane = s.FilesDetailsPane;
            _filesHidden = s.FilesHidden;
            _panelOn = s.PanelOn ?? true;
            _panelHidden.UnionWith(s.PanelHidden ?? new());
            _panelApps.AddRange((s.PanelApps ?? new()).Where(a => !string.IsNullOrEmpty(a.Package)).DistinctBy(a => a.Package).Take(MaxPanelApps));
        }
        catch { /* a broken settings file just means starting from defaults */ }
    }

    void SaveState()
    {
        try
        {
            // Every save also files the current options under the phone they belong to.
            if (_phoneKey.Length > 0) _phoneOpts[_phoneKey] = new(_s);
            var s = new Saved { CustomScrcpyPath = _customPath, AutoCheckUpdates = _autoCheck, SetupSeen = _setupSeen, StartWithWindows = _startWithWindows, CloseToTray = _closeToTray, TrayTipShown = _trayTipShown, AutoShow = _autoShow, LastUpdateCheck = _lastUpdateCheck, Pinned = new(_pinned), PinnedApps = new(_pinnedApps), Serial = _serial, WifiAddress = _wifiAddress.Length > 0 ? _wifiAddress : null, Lang = _lang, Theme = _theme, FilesSort = _filesSort, FilesSortDesc = _filesSortDesc, FilesView = _filesView, FilesDetailsPane = _filesPane, FilesHidden = _filesHidden, PanelOn = _panelOn, PanelHidden = new(_panelHidden), PanelApps = new(_panelApps), Opts = new(_s), PhoneKey = _phoneKey.Length > 0 ? _phoneKey : null, PhoneOpts = _phoneOpts.ToDictionary(e => e.Key, e => new Dictionary<string, string>(e.Value)) };
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            File.WriteAllText(StateFile, JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* not being able to save settings must not block using the app */ }
    }

    async Task ResetAsync()
    {
        var dlg = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            FlowDirection = Root.FlowDirection,
            Title = T("set.reset"),
            Content = T("reset.confirm"),
            PrimaryButtonText = T("reset.yes"),
            CloseButtonText = T("cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        _s.Clear();
        SaveState(); // also empties this phone's saved copy; other phones keep theirs
        ShowPage(_page);
    }

    // =====================================================================  Home

    UIElement HomePage()
    {
        var p = PagePanel(T("home.title"), T("home.sub"));
        _homePanel = p;
        p.Children.Add(_devCard = DeviceCard());
        if ((_devices.FirstOrDefault(d => d.Serial == _serial) ?? _devices.FirstOrDefault())?.Status == "device")
        {
            p.Children.Add(ToolsCard());
            if (_pinnedApps.Count > 0) p.Children.Add(PinnedAppsSection());
        }

        // What do you want to do?
        p.Children.Add(Section(T("home.what")));
        int mode = S("video-source") == "camera" ? 1 : S("no-video") == "1" ? 2 : 0;
        var modes = new RadioButtons { MaxColumns = 3, SelectedIndex = mode };
        modes.Items.Add(T("mode.screen"));
        modes.Items.Add(T("mode.camera"));
        modes.Items.Add(T("mode.audio"));
        modes.SelectedIndex = mode;
        modes.SelectionChanged += (_, _) =>
        {
            if (modes.SelectedIndex < 0 || modes.SelectedIndex == mode) return;
            Put("video-source", modes.SelectedIndex == 1 ? "camera" : "");
            Put("no-video", modes.SelectedIndex == 2 ? "1" : "");
            SaveState();
            ShowPage("home");
        };
        p.Children.Add(new Border { Style = St("Card"), Child = modes });

        if (mode == 1)
        {
            var cam = new ComboBox { MinWidth = 180 };
            cam.Items.Add(T("cam.default"));
            cam.Items.Add(T("cam.front"));
            cam.Items.Add(T("cam.back"));
            cam.SelectedIndex = S("camera-facing") switch { "front" => 1, "back" => 2, _ => 0 };
            cam.SelectionChanged += (_, _) => Set("camera-facing", cam.SelectedIndex switch { 1 => "front", 2 => "back", _ => "" });
            p.Children.Add(Card("", T("q.camera"), T("q.camera.d"), cam));
        }

        if (mode == 0) p.Children.Add(PresetsSection());

        p.Children.Add(Section(T("home.quick")));

        if (mode != 2)
        {
            int q = CurrentQuality();
            var quality = new ComboBox { MinWidth = 180 };
            quality.Items.Add(T("q.best"));
            quality.Items.Add(T("q.balanced"));
            quality.Items.Add(T("q.light"));
            if (q == 3) quality.Items.Add(T("q.custom"));
            quality.SelectedIndex = q;
            quality.SelectionChanged += (_, _) =>
            {
                switch (quality.SelectedIndex)
                {
                    case 0: Put("max-size", ""); Put("video-bit-rate", ""); Put("max-fps", ""); break;
                    case 1: Put("max-size", "1280"); Put("video-bit-rate", "4M"); Put("max-fps", ""); break;
                    case 2: Put("max-size", "1024"); Put("video-bit-rate", "2M"); Put("max-fps", "30"); break;
                    default: return;
                }
                Changed();
            };
            p.Children.Add(Card("", T("q.quality"), T("q.quality.d"), quality));
        }

        p.Children.Add(Card("", T("q.sound"), T("q.sound.d"), Toggle(S("no-audio") != "1", v => Set("no-audio", v ? "" : "1"))));
        if (mode == 0)
        {
            p.Children.Add(Card("", T("q.control"), T("q.control.d"), Toggle(S("no-control") != "1", v => Set("no-control", v ? "" : "1"))));
            p.Children.Add(Card("", T("q.screenoff"), T("q.screenoff.d"), FlagToggle("turn-screen-off")));
            p.Children.Add(Card("", T("q.awake"), T("q.awake.d"), FlagToggle("stay-awake")));
            p.Children.Add(Card("", T("q.touches"), T("q.touches.d"), FlagToggle("show-touches")));
        }
        if (mode != 2)
        {
            p.Children.Add(Card("", T("q.top"), T("q.top.d"), FlagToggle("always-on-top")));
            p.Children.Add(Card("", T("q.full"), T("q.full.d"), FlagToggle("fullscreen")));
        }
        p.Children.Add(Card("", T("q.record"), T("q.record.d"), FlagToggle(AutoRecord)));
        p.Children.Add(Card("", T("q.wifi"), T("q.wifi.d"), Toggle(S("tcpip").StartsWith('1'), v => Set("tcpip", v ? "1|" : ""))));

        if (_pinned.Count > 0)
        {
            p.Children.Add(Section(T("home.pinned")));
            foreach (var flag in _pinned)
            {
                var o = Options.All.FirstOrDefault(x => x.Flag == flag);
                if (o != null) p.Children.Add(OptRow(o));
            }
        }

        // Footer
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0), ColumnSpacing = 12 };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var more = new HyperlinkButton { Content = T("home.more"), Padding = new Thickness(4, 6, 4, 6) };
        more.Click += (_, _) => Go("all");
        footer.Children.Add(more);
        _activeText = new TextBlock { Style = St("Secondary"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(_activeText, 1);
        footer.Children.Add(_activeText);
        var reset = new Button { Content = T("home.reset") };
        reset.Click += async (_, _) => await ResetAsync();
        Grid.SetColumn(reset, 2);
        footer.Children.Add(reset);
        p.Children.Add(footer);
        return p;
    }

    ToggleSwitch FlagToggle(string key) => Toggle(S(key) == "1", v => Set(key, v ? "1" : ""));

    int CurrentQuality() => (S("max-size"), S("video-bit-rate"), S("max-fps")) switch
    {
        ("", "", "") => 0,
        ("1280", "4M", "") => 1,
        ("1024", "2M", "30") => 2,
        _ => 3,
    };

    Border DeviceCard()
    {
        var refresh = IconButton("", T("dev.refresh"));
        refresh.Click += async (_, _) => await RefreshDevicesAsync();

        var howto = new Button { Content = T("dev.howto") };
        howto.Click += (_, _) => Go("setup");

        if (_devices.Count == 0)
        {
            var none = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (_wifiAddress.Length > 0)
            {
                var reconnect = new Button { Content = T("wifi.reconnect") };
                reconnect.Click += async (_, _) => await ReconnectWifiAsync(false);
                none.Children.Add(reconnect);
            }
            var noCable = new Button { Content = T("wifi.open") };
            noCable.Click += async (_, _) => await ShowWirelessDialogAsync();
            none.Children.Add(noCable);
            none.Children.Add(howto);
            none.Children.Add(refresh);
            return Card("", T("dev.none"), T("dev.help"), none);
        }

        var current = _devices.FirstOrDefault(d => d.Serial == _serial) ?? _devices[0];
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (current.Status != "device") right.Children.Add(howto);
        if (_devices.Count > 1)
        {
            var pick = new ComboBox { MinWidth = 200 };
            foreach (var d in _devices) pick.Items.Add(DeviceLabel(d));
            pick.SelectedIndex = _devices.IndexOf(current);
            pick.SelectionChanged += (_, _) =>
            {
                if (pick.SelectedIndex < 0) return;
                _serial = _devices[pick.SelectedIndex].Serial;
                ApplyPhoneKey();
                SaveState();
                UpdateRunState();
                ShowPage("home");
            };
            ToolTipService.SetToolTip(pick, T("dev.choose"));
            right.Children.Add(pick);
        }
        right.Children.Add(refresh);
        // Android version, battery and storage on a second line once they have been read (see MainWindow.PhoneInfo.cs).
        var info = current.Status == "device" ? PhoneInfoText(current.Serial) : "";
        var desc = info.Length > 0 ? DeviceStatusText(current) + "\n" + info : DeviceStatusText(current);
        return Card("", DeviceLabel(current), desc, right);    }

    static string DeviceStatusText(DeviceItem d) => d.Status switch
    {
        "device" => T("dev.ready"),
        "unauthorized" => T("dev.unauthorized"),
        _ => T("dev.offline"),
    };

    // =====================================================================  All options

    UIElement AllPage()
    {
        var p = PagePanel(T("all.title"), T("all.sub"));
        var search = new AutoSuggestBox { PlaceholderText = T("all.search"), QueryIcon = new SymbolIcon(Symbol.Find), Margin = new Thickness(0, 0, 0, 8) };
        var list = new StackPanel { Spacing = 6 };

        void Fill()
        {
            list.Children.Clear();
            _catCounts.Clear();
            var q = search.Text.Trim();
            if (q.Length == 0)
            {
                foreach (var (id, glyph) in Options.Cats)
                {
                    var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(0, 14, 0, 14) };
                    head.Children.Add(new FontIcon { Glyph = glyph, FontSize = 18 });
                    head.Children.Add(new TextBlock { Text = T("cat." + id), Style = St("BodyTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
                    var count = new TextBlock { Style = St("Secondary"), VerticalAlignment = VerticalAlignment.Center };
                    head.Children.Add(count);
                    _catCounts[id] = count;

                    var body = new StackPanel { Spacing = 6 };
                    var exp = new Expander
                    {
                        Header = head, Content = body,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    };
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(exp, T("cat." + id));
                    exp.Expanding += (_, _) =>
                    {
                        if (body.Children.Count > 0) return;
                        foreach (var o in Options.All.Where(o => o.Cat == id)) body.Children.Add(OptRow(o));
                    };
                    list.Children.Add(exp);
                }
            }
            else
            {
                var key = q.TrimStart('-');
                bool Has(string s) => s.Contains(q, StringComparison.OrdinalIgnoreCase);
                var hits = Options.All.Where(o => o.Flag.Contains(key, StringComparison.OrdinalIgnoreCase)
                                               || Has(o.En) || Has(o.EnDesc) || Has(o.Ar) || Has(o.ArDesc)).ToList();
                list.Children.Add(Tx(hits.Count == 0 ? T("all.noresults") : $"{hits.Count} {T("all.results")}", "Secondary"));
                foreach (var o in hits) list.Children.Add(OptRow(o));
            }
            RefreshDerived();
        }

        search.TextChanged += (_, _) => Fill();
        p.Children.Add(search);
        p.Children.Add(list);
        Fill();
        return p;
    }

    Border OptRow(Opt o)
    {
        FrameworkElement control;
        var state = S(o.Flag);
        switch (o.Kind)
        {
            case Kind.Flag:
                control = FlagToggle(o.Flag);
                break;

            case Kind.Choice:
            {
                var cb = new ComboBox { MinWidth = 200 };
                cb.Items.Add(T("default"));
                var choices = (o.Choices ?? Array.Empty<string>()).ToList();
                if (state.Length > 0 && !choices.Contains(state)) choices.Add(state);
                foreach (var c in choices) cb.Items.Add(c);
                cb.SelectedIndex = state.Length == 0 ? 0 : choices.IndexOf(state) + 1;
                cb.SelectionChanged += (_, _) => Set(o.Flag, cb.SelectedIndex <= 0 ? "" : choices[cb.SelectedIndex - 1]);
                control = cb;
                break;
            }

            case Kind.OptValue:
            {
                bool on = state.StartsWith('1');
                var tb = ValueBox(o, state.Length > 2 ? state[2..] : "", 170);
                tb.IsEnabled = on;
                ToggleSwitch sw = null!;
                sw = Toggle(on, v => { tb.IsEnabled = v; Set(o.Flag, v ? "1|" + tb.Text.Trim() : ""); });
                tb.TextChanged += (_, _) => { if (sw.IsOn) Set(o.Flag, "1|" + tb.Text.Trim()); };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
                sp.Children.Add(tb);
                sp.Children.Add(sw);
                control = sp;
                break;
            }

            case Kind.SaveFile:
            {
                var tb = ValueBox(o, state, 200);
                tb.TextChanged += (_, _) => Set(o.Flag, tb.Text.Trim());
                var browse = new Button { Content = T("browse") };
                browse.Click += async (_, _) =>
                {
                    var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.VideosLibrary, SuggestedFileName = "Twindro-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") };
                    WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
                    picker.FileTypeChoices.Add("MP4", new List<string> { ".mp4" });
                    picker.FileTypeChoices.Add("Matroska", new List<string> { ".mkv" });
                    picker.FileTypeChoices.Add("Audio", new List<string> { ".m4a", ".mka", ".opus", ".aac", ".flac", ".wav" });
                    var file = await picker.PickSaveFileAsync();
                    if (file != null) tb.Text = file.Path;
                };
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                sp.Children.Add(tb);
                sp.Children.Add(browse);
                control = sp;
                break;
            }

            default:
            {
                var tb = ValueBox(o, state, 220);
                tb.TextChanged += (_, _) => Set(o.Flag, tb.Text.Trim());
                control = tb;
                break;
            }
        }
        var pin = new ToggleButton
        {
            IsChecked = _pinned.Contains(o.Flag), Padding = new Thickness(8),
            Content = new FontIcon { Glyph = "\uE718", FontSize = 14 },
        };
        void Describe()
        {
            var tip = T(pin.IsChecked == true ? "pin.remove" : "pin.add");
            ToolTipService.SetToolTip(pin, tip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(pin, tip + ": " + o.Title);
        }
        Describe();
        pin.Click += (_, _) =>
        {
            if (pin.IsChecked == true) { if (!_pinned.Contains(o.Flag)) _pinned.Add(o.Flag); }
            else _pinned.Remove(o.Flag);
            SaveState();
            Describe();
            // On Home the row itself has to disappear; rebuild once this click has finished.
            if (_page == "home") DispatcherQueue.TryEnqueue(() => { if (_page == "home") ShowPage("home"); });
        };
        var withPin = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        withPin.Children.Add(control);
        withPin.Children.Add(pin);
        return Card(null, o.Title, o.Desc, withPin, o.Flag);
    }

    static TextBox ValueBox(Opt o, string text, double width) => new()
    {
        Text = text, Width = width, FlowDirection = FlowDirection.LeftToRight,
        // Marked as an example so the placeholder is not mistaken for a value that is already set.
        PlaceholderText = o.Hint == null ? "" : (Ar ? "مثال: " : "e.g. ") + o.Hint,
    };

    // =====================================================================  Command & log

    UIElement LogPage()
    {
        var p = PagePanel(T("log.title"), T("log.sub"));

        // Command
        p.Children.Add(Section(T("log.cmd")));
        var cmdGrid = new Grid { ColumnSpacing = 12 };
        cmdGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cmdGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _cmdText = new TextBlock { Style = St("Mono"), FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
        cmdGrid.Children.Add(_cmdText);
        var copy = IconButton("", T("log.copy"));
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.Click += (_, _) =>
        {
            var data = new DataPackage();
            data.SetText(_cmdText?.Text ?? "");
            Clipboard.SetContent(data);
            ShowInfo(InfoBarSeverity.Success, T("log.copied"), "");
        };
        Grid.SetColumn(copy, 1);
        cmdGrid.Children.Add(copy);
        p.Children.Add(new Border { Style = St("Card"), Child = cmdGrid });

        // Ask the phone
        p.Children.Add(Section(T("log.info")));
        var tools = new StackPanel { Spacing = 10 };
        tools.Children.Add(Tx(T("log.info.d"), "Secondary"));
        var toolGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int i = 0; i < 3; i++) toolGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var toolDefs = new[]
        {
            ("log.displays", "--list-displays"), ("log.cameras", "--list-cameras"), ("log.camsizes", "--list-camera-sizes"),
            ("log.encoders", "--list-encoders"), ("log.apps", "--list-apps"), ("log.version", "--version"),
        };
        for (int i = 0; i < toolDefs.Length; i++)
        {
            var (label, flag) = toolDefs[i];
            var b = new Button { Content = T(label), HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += (_, _) => RunTool(flag);
            Grid.SetColumn(b, i % 3);
            Grid.SetRow(b, i / 3);
            toolGrid.Children.Add(b);
        }
        tools.Children.Add(toolGrid);
        p.Children.Add(new Border { Style = St("Card"), Child = tools });

        // Log
        var logHead = new Grid { Margin = new Thickness(0, 16, 0, 2) };
        logHead.Children.Add(new TextBlock { Text = T("log.log"), Style = St("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0) });
        var clear = new Button { Content = T("log.clear"), HorizontalAlignment = HorizontalAlignment.Right };
        clear.Click += (_, _) => { lock (_log) _log.Clear(); RenderLog(); };
        logHead.Children.Add(clear);
        p.Children.Add(logHead);
        _logText = new TextBlock { Style = St("Mono"), FontSize = 12.5, FlowDirection = FlowDirection.LeftToRight };
        _logScroll = new ScrollViewer { Content = _logText, Height = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight };
        p.Children.Add(new Border { Style = St("Card"), Child = _logScroll });
        RenderLog();
        return p;
    }

    void Log(string line)
    {
        lock (_log)
        {
            _log.AppendLine(line);
            if (_log.Length > 200_000) _log.Remove(0, 100_000);
        }
        if (Interlocked.Exchange(ref _logPending, 1) == 0)
            DispatcherQueue.TryEnqueue(() => { _logPending = 0; RenderLog(); });
    }

    void RenderLog()
    {
        if (_logText == null || _logScroll == null) return;
        string text;
        lock (_log) text = _log.ToString();
        _logText.Text = text.Length == 0 ? T("log.empty") : text.TrimEnd();
        _logScroll.UpdateLayout();
        _logScroll.ChangeView(null, _logScroll.ScrollableHeight, null, true);
    }

    // =====================================================================  Settings

    UIElement SettingsPage()
    {
        var p = PagePanel(T("set.title"), null);

        p.Children.Add(Section(T("set.startup.sec")));
        ToggleSwitch startSw = null!;
        startSw = Toggle(_startWithWindows, v => { if (!_startToggleSync) _ = SetStartWithWindowsAsync(v, startSw); });
        p.Children.Add(Card("", T("set.startup"), T("set.startup.d"), startSw));
        // The real system state wins over what was saved (the user can also change it in Windows Settings).
        _ = SyncStartWithWindowsAsync(startSw);
        p.Children.Add(Card("", T("set.tray"), T("set.tray.d"), Toggle(_closeToTray, v => { _closeToTray = v; SaveState(); })));
        p.Children.Add(Card("", T("set.autoshow"), T("set.autoshow.d"), Toggle(_autoShow, v => { _autoShow = v; SaveState(); UpdateAutoShowPolling(); })));
        AddPanelSettings(p);
        p.Children.Add(Section(T("set.general")));

        var lang = new ComboBox { MinWidth = 180 };
        lang.Items.Add("العربية");
        lang.Items.Add("English");
        lang.SelectedIndex = _lang == "ar" ? 0 : 1;
        lang.SelectionChanged += (_, _) =>
        {
            var chosen = lang.SelectedIndex == 0 ? "ar" : "en";
            if (chosen == _lang) return;
            _lang = chosen;
            SaveState();
            // Rebuild after the ComboBox has finished closing its dropdown.
            DispatcherQueue.TryEnqueue(() => { BuildUi(); UpdateStatus(); RebuildPanels(); });
        };
        p.Children.Add(Card("", T("set.lang"), T("set.lang.d"), lang));

        var theme = new ComboBox { MinWidth = 180 };
        theme.Items.Add(T("theme.system"));
        theme.Items.Add(T("theme.light"));
        theme.Items.Add(T("theme.dark"));
        theme.SelectedIndex = _theme switch { "light" => 1, "dark" => 2, _ => 0 };
        theme.SelectionChanged += (_, _) =>
        {
            _theme = theme.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
            SaveState();
            ApplyTheme();
        };
        p.Children.Add(Card("", T("set.theme"), T("set.theme.d"), theme));

        // scrcpy location
        var pathBox = new TextBox { Text = _scrcpyPath, FlowDirection = FlowDirection.LeftToRight, IsReadOnly = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        var browse = new Button { Content = T("browse") };
        browse.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            picker.FileTypeFilter.Add(".exe");
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            _customPath = _scrcpyPath = file.Path;
            pathBox.Text = _scrcpyPath;
            SaveState();
        };
        var find = new Button { Content = T("set.path.find") };
        find.Click += (_, _) =>
        {
            _customPath = "";
            _scrcpyPath = FindScrcpy() ?? "";
            pathBox.Text = _scrcpyPath;
            SaveState();
            if (_scrcpyPath.Length == 0) ScrcpyExe();
        };
        var pathRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(pathBox);
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        Grid.SetColumn(find, 2);
        pathRow.Children.Add(find);
        var pathPanel = new StackPanel { Spacing = 2 };
        pathPanel.Children.Add(Tx(T("set.path"), "BodyTextBlockStyle"));
        pathPanel.Children.Add(Tx(T("set.path.d"), "Secondary"));
        pathPanel.Children.Add(pathRow);
        p.Children.Add(new Border { Style = St("Card"), Child = pathPanel });

        var reset = new Button { Content = T("reset.yes") };
        reset.Click += async (_, _) => await ResetAsync();
        p.Children.Add(Card("", T("set.reset"), T("set.reset.d"), reset));
        return p;
    }

    // =====================================================================  scrcpy / adb

    static string? FindScrcpy()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "scrcpy", "scrcpy.exe");
        if (File.Exists(bundled)) return bundled;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "scrcpy.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        try
        {
            var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(winget))
                foreach (var d in Directory.GetDirectories(winget, "Genymobile.scrcpy*"))
                {
                    var hit = Directory.EnumerateFiles(d, "scrcpy.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (hit != null) return hit;
                }
        }
        catch { }
        return null;
    }

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    string AdbPath()
    {
        if (File.Exists(_scrcpyPath))
        {
            var adb = Path.Combine(Path.GetDirectoryName(_scrcpyPath)!, "adb.exe");
            if (File.Exists(adb)) return adb;
        }
        return "adb";
    }

    /// <param name="onlyIfChanged">Background polling: leave the page and status alone when the list is the same.</param>
    async Task RefreshDevicesAsync(bool quiet = false, bool onlyIfChanged = false)
    {
        var found = new List<DeviceItem>();
        try
        {
            var psi = new ProcessStartInfo(AdbPath())
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            };
            psi.ArgumentList.Add("devices");
            psi.ArgumentList.Add("-l");
            using var p = Process.Start(psi)!;
            var output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            foreach (var line in output.Split('\n').Skip(1))
            {
                var parts = line.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                var model = parts.FirstOrDefault(x => x.StartsWith("model:"))?[6..].Replace('_', ' ');
                found.Add(new DeviceItem(parts[0], model ?? parts[0], parts[1]));
            }
            if (!quiet) Log($"[adb] {found.Count} device(s) found");
        }
        catch (Exception ex)
        {
            Log("[adb] " + ex.Message);
        }

        bool same = onlyIfChanged && found.SequenceEqual(_devices);
        _devices = found;
        if (found.Count > 0 && found.All(d => d.Serial != _serial)) _serial = found[0].Serial;
        AutoShowCheck();
        bool swapped = ApplyPhoneKey();
        _ = RefreshPhoneInfoAsync();
        if (same && !swapped) return;
        UpdateStatus();
        if (_page == "home" || (swapped && _page == "all")) ShowPage(_page);
        else if (_page == "setup") UpdateSetupStatus();
    }

    void UpdateRunState()
    {
        bool running = IsSelectedRunning;
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new FontIcon { Glyph = running ? "" : "", FontSize = 14 });
        sp.Children.Add(new TextBlock { Text = T(running ? "stop" : "start"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _startBtn.Content = sp;
        _startBtn.Style = St(running ? "DefaultButtonStyle" : "AccentButtonStyle");
        UpdateStatus();
    }

    void UpdateStatus()
    {
        var d = SelectedDevice;
        bool selRunning = IsSelectedRunning;
        string text;
        if (d == null) text = selRunning ? T("status.running") : T("status.none");
        else if (selRunning) text = $"{DisplayName(d)} — {T("status.showing")}";
        else text = d.Status == "device" ? $"{DisplayName(d)} — {T("status.ready")}" : $"{DisplayName(d)} — {DeviceStatusText(d)}";
        int others = OtherRunningCount();
        if (others > 0) text += T(selRunning ? "status.more" : "status.others").Replace("{0}", others.ToString());
        _statusText.Text = text;
        UpdateTrayTip(text);
    }

    string? ScrcpyExe()
    {
        if (File.Exists(_scrcpyPath)) return _scrcpyPath;
        ShowInfo(InfoBarSeverity.Error, T("msg.noscrcpy"), T("msg.noscrcpy.d"), T("msg.download"), () => OpenUrl(DownloadUrl));
        return null;
    }

    async Task StartAsync()
    {
        var exe = ScrcpyExe();
        if (exe == null) return;
        if (IsSelectedRunning) return;

        // OTG and "connect to this address" do not need a phone that adb already sees.
        bool needsDevice = S("otg") != "1" && S("tcpip").Length <= 2;
        if (needsDevice)
        {
            _startBtn.IsEnabled = false;
            await RefreshDevicesAsync();
            _startBtn.IsEnabled = true;
            if (IsSelectedRunning) return; // the refresh may have auto-started it
            if (SelectedDevice?.Status != "device")
            {
                bool waiting = SelectedDevice?.Status == "unauthorized";
                ShowInfo(InfoBarSeverity.Warning, T("msg.nodevice"), waiting ? T("dev.unauthorized") : T("msg.nodevice.d"),
                    T("dev.howto"), () => Go("setup"));
                return;
            }
        }

        _info.IsOpen = false;
        var args = BuildArgs(out var recordPath);
        Launch(exe, args, track: true, recordPath, SelectedKey(), SelectedSerial);
    }

    void RunTool(string flag)
    {
        var exe = ScrcpyExe();
        if (exe == null) return;
        var args = new List<string>();
        if (flag != "--version" && SelectedKey().Length > 0) args.Add("--serial=" + SelectedKey());
        args.Add(flag);
        Launch(exe, args, track: false, null);
    }

    void Launch(string exe, List<string> args, bool track, string? recordPath, string key = "", string serial = "", bool isApp = false)
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            string? lastError = null;
            void OnLine(string? line)
            {
                if (line == null) return;
                if (line.StartsWith("ERROR: ")) lastError = line[7..];
                Log(line);
            }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Exited += (_, _) =>
            {
                int code = -1;
                try { code = p.ExitCode; } catch { }
                Log($"[exit code {code}]");
                DispatcherQueue.TryEnqueue(() =>
                {
                    _sessions.RemoveAll(s => s.Proc == p);
                    ClosePanel(p);
                    bool stoppedByUser = _stopping.Remove(p);
                    UpdateRunState();
                    RefreshDeviceCard();
                    if (!track) return;
                    if (code != 0 && !stoppedByUser)
                        ShowInfo(InfoBarSeverity.Error, T("msg.failed"), lastError ?? T("msg.failed.d"), T("msg.showlog"), () => Go("log"));
                    else if (recordPath != null && File.Exists(recordPath))
                        ShowInfo(InfoBarSeverity.Success, T("msg.recorded"), recordPath, T("msg.openfolder"),
                            () => Process.Start("explorer.exe", $"/select,\"{recordPath}\""));
                });
            };
            Log("> scrcpy " + string.Join(" ", args.Select(Quote)));
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (track)
            {
                var session = new Session(key, serial, p, isApp);
                _sessions.Add(session);
                if (!isApp) _ = AttachPanelAsync(session);
                UpdateRunState();
                RefreshDeviceCard();
            }
        }
        catch (Exception ex)
        {
            Log("[error] " + ex.Message);
            ShowInfo(InfoBarSeverity.Error, T("msg.failed"), ex.Message);
        }
    }

    async Task StopAsync()
    {
        var serial = SelectedSerial;
        // App windows are closed by their own window, not by the Stop button.
        foreach (var p in _sessions.Where(s => s.Serial == serial && !s.IsApp).Select(s => s.Proc).ToList())
        {
            _stopping.Add(p);
            // Closing the window lets scrcpy restore the phone's settings; kill only if that does not work.
            bool asked = false;
            try { asked = p.CloseMainWindow(); } catch { }
            if (asked)
            {
                try { await p.WaitForExitAsync(new CancellationTokenSource(2500).Token); } catch { }
            }
            try { if (!p.HasExited) p.Kill(); } catch { }
        }
    }
}
