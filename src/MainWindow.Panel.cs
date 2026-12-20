using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Twindro.L;

namespace Twindro;

// The side panel (SidePanel.cs) next to each phone window: its buttons, its settings and keeping it in step with the sessions.
public sealed partial class MainWindow
{
    const int MaxPanelApps = 10;

    /// <summary>The panel's phone keys: id (also the L key "panel.id" and the Settings checkbox) -> glyph and the adb shell commands to run.</summary>
    static readonly (string Id, string Glyph, string[][] Cmds)[] PanelKeys =
    {
        ("back", "", new[] { KeyEvent(4) }),
        ("home", "", new[] { KeyEvent(3) }),
        ("recents", "", new[] { KeyEvent(187) }),
        ("notifications", "", new[] { new[] { "cmd", "statusbar", "expand-notifications" } }),
        ("volup", "", new[] { KeyEvent(24) }),
        ("voldown", "", new[] { KeyEvent(25) }),
        ("lock", "", new[] { KeyEvent(26) }),
        // Only opens the PIN screen when the phone has one: the user types the PIN.
        ("wake", "", new[] { KeyEvent(224), new[] { "wm", "dismiss-keyguard" } }),
    };

    static string[] KeyEvent(int code) => new[] { "input", "keyevent", code.ToString() };

    static readonly string[] PanelIds = PanelKeys.Select(k => k.Id).Concat(new[] { "shot", "copyshot", "record" }).ToArray();

    bool _panelOn = true;
    readonly HashSet<string> _panelHidden = new();
    readonly List<PinnedApp> _panelApps = new();
    readonly Dictionary<Process, SidePanel> _panels = new();
    Microsoft.UI.Xaml.DispatcherTimer? _panelInfoTimer; // one for all panels: re-reads battery and Android version every minute

    /// <summary>The recorder buttons of one panel, kept in SidePanel.Ui so UpdateRecorderUi can reach them.</summary>
    sealed class PanelUi { public Button? Copy, Rec, Pause, Stop; public TextBlock? Time, Info; public string Serial = ""; }

    // =====================================================================  sessions

    /// <summary>Waits for the phone window of a new session, then puts a panel next to it.</summary>
    async Task AttachPanelAsync(Session s)
    {
        if (!_panelOn) return;
        IntPtr hwnd = IntPtr.Zero;
        for (int i = 0; i < 75 && hwnd == IntPtr.Zero; i++) // up to 15 s
        {
            await Task.Delay(200);
            try
            {
                if (s.Proc.HasExited) return;
                s.Proc.Refresh();
                hwnd = s.Proc.MainWindowHandle;
            }
            catch { return; }
        }
        if (hwnd == IntPtr.Zero || !_panelOn || !Alive(s.Proc) || _panels.ContainsKey(s.Proc)) return;
        try
        {
            var panel = new SidePanel(hwnd, (uint)s.Proc.Id, Root.RequestedTheme, new StackPanel(), Ar);
            _panels[s.Proc] = panel;
            panel.Closed += (_, _) =>
            {
                _panels.Remove(s.Proc);
                if (_panels.Count == 0) _panelInfoTimer?.Stop();
            };
            panel.SetContent(BuildPanelContent(panel, s), Ar);
            if (_panelInfoTimer == null)
            {
                _panelInfoTimer = new Microsoft.UI.Xaml.DispatcherTimer { Interval = InfoTtl };
                _panelInfoTimer.Tick += (_, _) => _ = PanelInfoAsync();
            }
            _panelInfoTimer.Start();
            _ = PanelInfoAsync();
        }
        catch (Exception ex) { Log("[panel] " + ex.Message); }
    }

    /// <summary>Reads the info of every panel's phone, then shows it.</summary>
    async Task PanelInfoAsync()
    {
        foreach (var serial in _panels.Values.Select(w => w.Ui).OfType<PanelUi>().Select(u => u.Serial).Distinct().ToList())
            await ReadPhoneInfoAsync(serial);
        UpdatePanelInfo();
    }

    /// <summary>Shows battery and Android version in each panel; the panel is fitted again when the text changed.</summary>
    void UpdatePanelInfo()
    {
        foreach (var w in _panels.Values)
            if (w.Ui is PanelUi ui && SetPanelInfo(ui)) w.Relayout();
    }

    bool SetPanelInfo(PanelUi ui)
    {
        if (ui.Info is not { } tb || !_phoneInfo.TryGetValue(ui.Serial, out var e)) return false;
        var lines = new List<string>();
        if (e.Info.Battery is int b) lines.Add(b + "%" + (e.Info.Charging ? "⚡" : ""));
        if (!string.IsNullOrEmpty(e.Info.Android)) lines.Add(string.Format(T("info.android"), e.Info.Android));
        var text = string.Join("\n", lines);
        if (tb.Text == text) return false;
        tb.Text = text;
        tb.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(tb, PhoneInfoText(ui.Serial));
        return true;
    }

    void ClosePanel(Process p)
    {
        if (_panels.Remove(p, out var w)) w.Close();
    }

    void CloseAllPanels()
    {
        foreach (var w in _panels.Values.ToList()) w.Close();
        _panels.Clear();
    }

    /// <summary>Builds the panel again after a settings or language change.</summary>
    void RebuildPanels()
    {
        foreach (var (p, w) in _panels)
            if (_sessions.FirstOrDefault(s => s.Proc == p) is { } s) w.SetContent(BuildPanelContent(w, s), Ar);
    }

    /// <summary>Creates the panels that are missing for running phone windows (the setting was just turned on).</summary>
    void EnsurePanels()
    {
        foreach (var s in _sessions.Where(s => !s.IsApp && Alive(s.Proc) && !_panels.ContainsKey(s.Proc)).ToList())
            _ = AttachPanelAsync(s);
    }

    void PanelChanged()
    {
        SaveState();
        RebuildPanels();
    }

    // =====================================================================  content

    static Button PanelButton(string glyph, string label)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 16 }, Width = 36, Height = 36, Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Center,
        };
        ToolTipService.SetToolTip(b, label);
        AutomationProperties.SetName(b, label);
        return b;
    }

    FrameworkElement BuildPanelContent(SidePanel panel, Session s)
    {
        var ui = new PanelUi();
        panel.Ui = ui;
        var stack = new StackPanel { Spacing = 4 };
        if (File.Exists(IconPngPath)) // shows this panel belongs to Twindro
        {
            var logo = new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(IconPngPath)), Width = 24, Height = 24, Margin = new Thickness(0, 4, 0, 2), HorizontalAlignment = HorizontalAlignment.Center };
            ToolTipService.SetToolTip(logo, "Twindro");
            stack.Children.Add(logo);
        }
        ui.Serial = s.Serial.Length > 0 ? s.Serial : SelectedSerial;
        ui.Info = Tx("", "Secondary");
        ui.Info.FontSize = 10;
        ui.Info.TextAlignment = TextAlignment.Center;
        ui.Info.Visibility = Visibility.Collapsed;
        stack.Children.Add(ui.Info);
        void Group(List<UIElement> items)
        {
            if (items.Count == 0) return;
            if (stack.Children.Count > 0)
                stack.Children.Add(new Border { Height = 1, Margin = new Thickness(6, 4, 6, 4), Background = new SolidColorBrush(Colors.Gray), Opacity = 0.4 });
            foreach (var i in items) stack.Children.Add(i);
        }
        bool On(string id) => !_panelHidden.Contains(id);

        var phone = new List<UIElement>();
        foreach (var (id, glyph, cmds) in PanelKeys)
        {
            if (!On(id)) continue;
            var b = PanelButton(glyph, T("panel." + id));
            b.Click += async (_, _) => await PanelKeyAsync(s.Serial, cmds);
            phone.Add(b);
        }
        Group(phone);

        var cap = new List<UIElement>();
        if (On("shot")) cap.Add(PanelShotButton("", "panel.shot", s.Serial, copy: false, ui));
        if (On("copyshot")) cap.Add(PanelShotButton("", "panel.copyshot", s.Serial, copy: true, ui));
        if (On("record"))
        {
            var rec = ui.Rec = PanelButton("", T("tools.recorder.rec"));
            var pause = ui.Pause = PanelButton("", T("tools.recorder.pause"));
            var stop = ui.Stop = PanelButton("", T("tools.recorder.stop"));
            rec.Click += async (_, _) => await TrayRunAsync(() => { RecorderStart(s.Key); return Task.CompletedTask; });
            pause.Click += async (_, _) => await TrayRunAsync(() =>
            {
                if (_rec != RecState.Paused) return RecorderPauseAsync();
                RecorderResume();
                return Task.CompletedTask;
            });
            stop.Click += async (_, _) => await TrayRunAsync(RecorderStopAsync);
            ui.Time = new TextBlock { FontSize = 11, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            cap.AddRange(new UIElement[] { rec, pause, stop, ui.Time });
        }
        Group(cap);

        var apps = new List<UIElement>();
        foreach (var a in _panelApps)
        {
            var b = PanelButton("", a.Name);
            if (a.Name.Length > 0) b.Content = new TextBlock { Text = char.ToUpperInvariant(a.Name[0]).ToString(), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
            var app = a;
            b.Click += (_, _) => OpenApp(app.Package, app.Name, s.Key, s.Serial);
            apps.Add(b);
        }
        Group(apps);

        var custom = PanelButton("", T("panel.customize"));
        custom.Click += (_, _) => { ShowMainWindow(); Go("settings"); };
        Group(new List<UIElement> { custom });

        SetPanelInfo(ui); // after a rebuild the info is already known
        ApplyRecorderState(ui.Copy, ui.Rec, ui.Pause, ui.Stop, ui.Time);
        return stack;
    }

    Button PanelShotButton(string glyph, string labelKey, string serial, bool copy, PanelUi ui)
    {
        var b = PanelButton(glyph, T(labelKey));
        if (copy) ui.Copy = b;
        b.Click += async (_, _) => await RunToolAsync(b, async () =>
        {
            await TrayRunAsync(() => TakeScreenshotAsync(copy, serial));
            if (!_info.IsOpen || _info.Severity != InfoBarSeverity.Success) return;
            var icon = (FontIcon)b.Content; // a check mark for a moment
            icon.Glyph = "";
            await Task.Delay(1200);
            icon.Glyph = glyph;
        });
        return b;
    }

    /// <summary>Quick phone keys: runs the commands one after the other and only logs a failure.</summary>
    async Task PanelKeyAsync(string serial, string[][] cmds)
    {
        foreach (var cmd in cmds)
        {
            var (code, output) = await RunAdbAsync(new[] { "shell" }.Concat(cmd), quiet: true, serial: serial);
            if (code == 0) continue;
            Log("[panel] " + string.Join(" ", cmd) + ": " + output);
            return;
        }
    }

    // =====================================================================  Settings

    void AddPanelSettings(StackPanel p)
    {
        p.Children.Add(Section(T("panel.sec")));
        p.Children.Add(Card("", T("panel.show"), T("panel.show.d"), Toggle(_panelOn, v =>
        {
            _panelOn = v;
            SaveState();
            if (v) EnsurePanels(); else CloseAllPanels();
        })));

        var boxes = new StackPanel { Spacing = 2 };
        boxes.Children.Add(Tx(T("panel.buttons"), "BodyTextBlockStyle"));
        foreach (var id in PanelIds)
        {
            var cb = new CheckBox { Content = T("panel." + id), IsChecked = !_panelHidden.Contains(id), MinWidth = 0 };
            var key = id;
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true) _panelHidden.Remove(key); else _panelHidden.Add(key);
                PanelChanged();
            };
            boxes.Children.Add(cb);
        }
        p.Children.Add(new Border { Style = St("Card"), Child = boxes });

        var appsBox = new StackPanel { Spacing = 6 };
        void Fill()
        {
            appsBox.Children.Clear();
            appsBox.Children.Add(Tx(T("panel.apps"), "BodyTextBlockStyle"));
            appsBox.Children.Add(Tx(T("panel.apps.d"), "Secondary"));
            foreach (var a in _panelApps.ToList())
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
                var rm = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
                AutomationProperties.SetName(rm, T("panel.app.remove").Replace("{0}", a.Name));
                ToolTipService.SetToolTip(rm, T("panel.app.remove").Replace("{0}", a.Name));
                var app = a;
                rm.Click += (_, _) => { _panelApps.RemoveAll(x => x.Package == app.Package); PanelChanged(); Fill(); };
                Grid.SetColumn(rm, 1);
                row.Children.Add(rm);
                appsBox.Children.Add(row);
            }
            var add = IconButton("", T("panel.addapp"));
            add.IsEnabled = _panelApps.Count < MaxPanelApps;
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Click += async (_, _) => { if (await AddPanelAppAsync()) { PanelChanged(); Fill(); } };
            appsBox.Children.Add(add);
        }
        Fill();
        p.Children.Add(new Border { Style = St("Card"), Child = appsBox });
    }

    /// <summary>Lets the user pick one of the connected phone's apps; true when one was added.</summary>
    async Task<bool> AddPanelAppAsync()
    {
        if (SelectedDevice?.Status != "device")
        {
            ShowInfo(InfoBarSeverity.Warning, T("msg.nodevice"), T("msg.nodevice.d"), T("dev.howto"), () => Go("setup"));
            return false;
        }
        var exe = ScrcpyExe();
        if (exe == null) return false;

        List<AppEntry> all = new();
        var search = new TextBox { PlaceholderText = T("apps.search") };
        AutomationProperties.SetName(search, T("apps.search"));
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 320 };
        var status = new TextBlock { Text = T("apps.loading"), TextWrapping = TextWrapping.Wrap };
        var body = new StackPanel { Spacing = 8, MinWidth = 320 };
        body.Children.Add(search);
        body.Children.Add(status);
        body.Children.Add(list);
        var dlg = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            FlowDirection = Root.FlowDirection,
            Title = T("panel.addapp"),
            Content = body,
            PrimaryButtonText = T("panel.add"),
            CloseButtonText = T("cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };

        void Filter()
        {
            var q = search.Text.Trim();
            list.Items.Clear();
            foreach (var a in all.Where(a => q.Length == 0 ? !a.IsSystem
                         : a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.Package.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(200))
                list.Items.Add(new ListViewItem { Content = a.Name, Tag = a });
        }
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => dlg.IsPrimaryButtonEnabled = list.SelectedItem != null;

        var serial = SelectedSerial;
        _ = LoadAsync();
        async Task LoadAsync()
        {
            if (!_appCache.TryGetValue(serial, out var apps))
            {
                apps = await ListAppsAsync(exe);
                if (apps != null) _appCache[serial] = apps;
            }
            status.Visibility = apps == null ? Visibility.Visible : Visibility.Collapsed;
            status.Text = T("apps.fail.d");
            if (apps != null) { all = apps; Filter(); }
        }

        if (await dlg.ShowAsync() != ContentDialogResult.Primary || (list.SelectedItem as ListViewItem)?.Tag is not AppEntry pick) return false;
        if (_panelApps.Count >= MaxPanelApps || _panelApps.Any(a => a.Package == pick.Package)) return false;
        _panelApps.Add(new PinnedApp(pick.Package, pick.Name));
        return true;
    }
}
