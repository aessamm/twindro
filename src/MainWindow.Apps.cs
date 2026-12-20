using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using static Twindro.L;

namespace Twindro;

// "Phone apps": list the phone's apps and open each one in its own scrcpy window (virtual display).
public sealed partial class MainWindow
{
    sealed record AppEntry(string Name, string Package, bool IsSystem);

    /// <summary>An app pinned to Home. Shared by all phones; stored in state.json.</summary>
    sealed record PinnedApp(string Package, string Name);

    readonly List<PinnedApp> _pinnedApps = new();

    // The app list per phone serial, kept until the user presses Refresh (reading it takes a few seconds).
    readonly Dictionary<string, List<AppEntry>> _appCache = new();

    // Options passed on to an app window. Anything else (video source, recording, fullscreen, display-id…)
    // would conflict with --new-display, so it is left out.
    static readonly string[] AppPassThrough =
    {
        "keyboard", "mouse", "no-audio", "no-control", "stay-awake", "show-touches",
        "video-bit-rate", "max-fps", "max-size", "always-on-top",
    };

    const int MinAppSdk = 30; // Android 11: the first version where --new-display --start-app works

    // =====================================================================  list parsing

    // `scrcpy --list-apps` prints " * Name<padding>package" for system apps and " - Name<padding>package" for
    // user apps. A name too long for its column is on its own line, with the package alone on the next one.
    static readonly Regex AppLine = new(@"^ ([*-]) (.*?)\s{2,}(\S+)\s*$", RegexOptions.Compiled);

    static List<AppEntry> ParseApps(string output)
    {
        var apps = new List<AppEntry>();
        string? pendingName = null;
        bool pendingSystem = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 3 && line[0] == ' ' && (line[1] == '*' || line[1] == '-') && line[2] == ' ')
            {
                bool system = line[1] == '*';
                var m = AppLine.Match(line);
                if (m.Success) { apps.Add(new AppEntry(m.Groups[2].Value.Trim(), m.Groups[3].Value, system)); pendingName = null; }
                else { pendingName = line[3..].Trim(); pendingSystem = system; }
            }
            else if (pendingName != null)
            {
                var pkg = line.Trim();
                if (pkg.Length > 0 && !pkg.Contains(' ')) apps.Add(new AppEntry(pendingName, pkg, pendingSystem));
                pendingName = null;
            }
        }
        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Package).ToList();
    }

    /// <summary>Runs scrcpy hidden and returns its exit code with stdout and stderr together. Never throws.</summary>
    async Task<(int Code, string Output)> RunScrcpyCaptureAsync(string exe, List<string> args)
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
            Log("> scrcpy " + string.Join(" ", args.Select(Quote)));
            var sb = new StringBuilder();
            using var p = new Process { StartInfo = psi };
            void OnLine(string? line) { if (line != null) lock (sb) sb.AppendLine(line); }
            p.OutputDataReceived += (_, e) => OnLine(e.Data);
            p.ErrorDataReceived += (_, e) => OnLine(e.Data);
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return (-1, "Timed out");
            }
            string output;
            lock (sb) output = sb.ToString().TrimEnd();
            // The app list itself would flood the log; only a failure is worth keeping.
            if (p.ExitCode != 0) Log(output);
            return (p.ExitCode, output);
        }
        catch (Exception ex)
        {
            Log("[scrcpy] " + ex.Message);
            return (-1, ex.Message);
        }
    }

    /// <summary>The selected phone's apps, or null when scrcpy could not list them.</summary>
    async Task<List<AppEntry>?> ListAppsAsync(string exe)
    {
        var args = new List<string>();
        if (SelectedKey().Length > 0) args.Add("--serial=" + SelectedKey());
        args.Add("--list-apps");
        var (code, output) = await RunScrcpyCaptureAsync(exe, args);
        var apps = ParseApps(output);
        return code != 0 || (apps.Count == 0 && output.Contains("ERROR", StringComparison.Ordinal)) ? null : apps;
    }

    // =====================================================================  opening

    /// <summary>Opens one app in its own window on the selected phone (or on the phone given by key + serial), as a session that does not affect the Start/Stop button.</summary>
    void OpenApp(string package, string name, string? key = null, string? serial = null)
    {
        var exe = ScrcpyExe();
        if (exe == null) return;
        key ??= SelectedKey();
        var args = new List<string>();
        if (key.Length > 0) args.Add("--serial=" + key);
        args.Add("--window-title=" + name);
        args.Add("--new-display");
        args.Add("--start-app=" + package);
        foreach (var flag in AppPassThrough)
        {
            var o = Options.All.FirstOrDefault(x => x.Flag == flag);
            var a = o == null ? null : ToArg(o, S(flag));
            if (a != null) args.Add(a);
        }
        _info.IsOpen = false;
        Launch(exe, args, track: true, null, key, serial ?? SelectedSerial, isApp: true);
    }

    bool IsPinnedApp(string package) => _pinnedApps.Any(a => a.Package == package);

    void TogglePinnedApp(AppEntry app)
    {
        if (_pinnedApps.RemoveAll(a => a.Package == app.Package) == 0) _pinnedApps.Add(new PinnedApp(app.Package, app.Name));
        SaveState();
    }

    // =====================================================================  Home: pinned apps

    UIElement PinnedAppsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Section(T("apps.pinned")));
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var app in _pinnedApps)
        {
            var btn = IconButton("\uE71D", app.Name);
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.Padding = new Thickness(12, 10, 12, 10);
            ToolTipService.SetToolTip(btn, T("apps.pinned.tip"));
            AutomationProperties.SetName(btn, T("apps.open.named").Replace("{0}", app.Name));
            var a = app;
            btn.Click += (_, _) => OpenApp(a.Package, a.Name);
            grid.Children.Add(btn);
        }
        MakeResponsiveGrid(grid, w => w >= 600 ? 3 : w >= 460 ? 2 : 1);
        panel.Children.Add(new Border { Style = St("Card"), Child = grid });
        return panel;
    }

    // =====================================================================  page

    // One row: letter avatar, name + package, pin star, Open. Built once per recycled container and filled in ContainerContentChanging.
    const string AppRowXaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Grid ColumnSpacing='12' Padding='0,6'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/>
    </Grid.ColumnDefinitions>
    <Border Width='36' Height='36' CornerRadius='18' VerticalAlignment='Center' Background='{ThemeResource AccentFillColorDefaultBrush}'>
      <TextBlock x:Name='Letter' HorizontalAlignment='Center' VerticalAlignment='Center' FontWeight='SemiBold'
                 Foreground='{ThemeResource TextOnAccentFillColorPrimaryBrush}'/>
    </Border>
    <StackPanel Grid.Column='1' VerticalAlignment='Center'>
      <TextBlock x:Name='AppName' TextTrimming='CharacterEllipsis'/>
      <TextBlock x:Name='Pkg' Style='{StaticResource Secondary}' TextTrimming='CharacterEllipsis' FlowDirection='LeftToRight' HorizontalAlignment='Left'/>
    </StackPanel>
    <Button x:Name='Pin' Grid.Column='2' VerticalAlignment='Center' Background='Transparent' BorderThickness='0' Padding='8'>
      <FontIcon x:Name='PinIcon' FontSize='16'/>
    </Button>
    <Button x:Name='Open' Grid.Column='3' VerticalAlignment='Center' MinWidth='72'/>
  </Grid>
</DataTemplate>";

    UIElement AppsPage()
    {
        var p = PagePanel(T("apps.title"), T("apps.sub"));
        if (SelectedDevice?.Status != "device")
        {
            // Same empty state as the other pages: what is missing + one action.
            var howto = new Button { Content = T("dev.howto") };
            howto.Click += (_, _) => Go("setup");
            p.Children.Add(Card("\uE8EA", T("apps.none"), T("apps.none.d"), howto));
            return p;
        }

        var serial = SelectedSerial;
        List<AppEntry> all = new();
        bool showSystem = false, tooOld = false, failed = false;
        string query = "";

        var search = new TextBox { PlaceholderText = T("apps.search") };
        AutomationProperties.SetName(search, T("apps.search"));

        Action apply = () => { }; // set to ApplyFilter below; code above it needs a name to call
        var sysToggle = Toggle(false, v => { showSystem = v; apply(); });
        AutomationProperties.SetName(sysToggle, T("apps.system"));
        var refresh = IconButton("\uE72C", T("apps.refresh"));

        var options = new Grid { ColumnSpacing = 12 };
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        options.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        options.Children.Add(new TextBlock { Text = T("apps.system"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(sysToggle, 1);
        Grid.SetColumn(refresh, 2);
        options.Children.Add(sysToggle);
        options.Children.Add(refresh);

        var loading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed };
        loading.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        loading.Children.Add(new TextBlock { Text = T("apps.loading"), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });

        var oldBar = new InfoBar
        {
            Severity = InfoBarSeverity.Warning, IsOpen = true, IsClosable = false,
            Title = T("apps.old"), Message = T("apps.old.d"), Visibility = Visibility.Collapsed,
        };
        var msg = Tx("", "Secondary");
        msg.Margin = new Thickness(2, 12, 0, 0);

        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            ItemTemplate = (DataTemplate)XamlReader.Load(AppRowXaml),
        };
        AutomationProperties.SetName(list, T("apps.title"));
        var listCard = new Border { Style = St("Card"), Child = list, Padding = new Thickness(8, 4, 8, 4) };

        // The page is already inside a ScrollViewer, so the list needs a height limit or it would not virtualise.
        void FitList(object? s, SizeChangedEventArgs? e) => list.MaxHeight = Math.Max(240, _host.ActualHeight - 330);
        list.Loaded += (_, _) => { _host.SizeChanged += FitList; FitList(null, null); };
        list.Unloaded += (_, _) => _host.SizeChanged -= FitList;

        void Open(AppEntry a) => OpenApp(a.Package, a.Name);

        list.ContainerContentChanging += (_, a) =>
        {
            if (a.InRecycleQueue || a.Item is not AppEntry app) return;
            var root = (FrameworkElement)a.ItemContainer.ContentTemplateRoot;
            var pin = (Button)root.FindName("Pin");
            var pinIcon = (FontIcon)root.FindName("PinIcon");
            var openBtn = (Button)root.FindName("Open");

            if (a.ItemContainer.Tag == null)
            {
                // Containers are recycled: wire the buttons once and read the current item when clicked.
                a.ItemContainer.Tag = "wired";
                var container = (ListViewItem)a.ItemContainer;
                openBtn.Content = T("apps.open");
                openBtn.Click += (_, _) => { if (container.Content is AppEntry cur) Open(cur); };
                pin.Click += (_, _) =>
                {
                    if (container.Content is not AppEntry cur) return;
                    TogglePinnedApp(cur);
                    ShowPinState(root, cur);
                };
                // A double-click on a button must not also count as a double-click on the row.
                pin.DoubleTapped += (_, e) => e.Handled = true;
                openBtn.DoubleTapped += (_, e) => e.Handled = true;
            }

            ((TextBlock)root.FindName("Letter")).Text = app.Name.Length > 0 ? char.ToUpperInvariant(app.Name[0]).ToString() : "?";
            ((TextBlock)root.FindName("AppName")).Text = app.Name;
            ((TextBlock)root.FindName("Pkg")).Text = app.Package;
            AutomationProperties.SetName(openBtn, T("apps.open.named").Replace("{0}", app.Name));
            AutomationProperties.SetName(a.ItemContainer, app.Name); // otherwise screen readers hear the record's ToString()
            ShowPinState(root, app);
        };
        list.DoubleTapped += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement { DataContext: AppEntry app }) Open(app);
        };
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && e.OriginalSource is ListViewItem && list.SelectedItem is AppEntry app)
            {
                e.Handled = true;
                Open(app);
            }
        };

        void ApplyFilter()
        {
            bool busy = !refresh.IsEnabled;
            var q = query.Trim();
            var rows = all.Where(a => (showSystem || !a.IsSystem) &&
                (q.Length == 0 || a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) || a.Package.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
            loading.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            oldBar.Visibility = !busy && tooOld ? Visibility.Visible : Visibility.Collapsed;
            bool showList = !busy && !tooOld && !failed && rows.Count > 0;
            listCard.Visibility = showList ? Visibility.Visible : Visibility.Collapsed;
            if (showList) list.ItemsSource = rows;
            msg.Text = failed ? T("apps.fail.d") : all.Count == 0 ? T("apps.empty") : T("apps.noresults");
            msg.Visibility = !busy && !tooOld && !showList ? Visibility.Visible : Visibility.Collapsed;
        }

        apply = ApplyFilter;

        // Reads the phone's apps (or the cache). Drops its result when the user has left the page meanwhile.
        async Task LoadAsync(bool force)
        {
            tooOld = failed = false;
            if (!force && _appCache.TryGetValue(serial, out var cached)) { all = cached; ApplyFilter(); return; }
            refresh.IsEnabled = false;
            all = new();
            ApplyFilter();
            try
            {
                // Opening an app in its own window needs Android 11; below that the list would be of no use.
                var (vc, vout) = await RunAdbAsync(new[] { "shell", "getprop", "ro.build.version.sdk" });
                if (vc == 0 && int.TryParse(LastLine(vout), out var sdk) && sdk < MinAppSdk) tooOld = true;
                else
                {
                    var exe = ScrcpyExe();
                    if (exe == null) failed = true;
                    else
                    {
                        var apps = await ListAppsAsync(exe);
                        if (apps == null)
                        {
                            failed = true;
                            if (_page == "apps")
                                ShowInfo(InfoBarSeverity.Error, T("apps.fail"), T("apps.fail.d"), T("msg.showlog"), () => Go("log"));
                        }
                        else { _appCache[serial] = apps; all = apps; }
                    }
                }
            }
            finally
            {
                refresh.IsEnabled = true;
                ApplyFilter(); // harmless when the page was replaced: these controls are no longer shown
            }
        }

        search.TextChanged += (_, _) => { query = search.Text; ApplyFilter(); };
        refresh.Click += async (_, _) => await LoadAsync(true);

        p.Children.Add(search);
        p.Children.Add(new Border { Style = St("Card"), Child = options });
        p.Children.Add(Tx(T("apps.hint"), "Secondary"));
        p.Children.Add(loading);
        p.Children.Add(oldBar);
        p.Children.Add(msg);
        p.Children.Add(listCard);
        ApplyFilter();
        _ = LoadAsync(false);
        return p;
    }

    /// <summary>Star glyph, tooltip and screen-reader name of a row's pin button.</summary>
    void ShowPinState(FrameworkElement root, AppEntry app)
    {
        bool pinned = IsPinnedApp(app.Package);
        var pin = (Button)root.FindName("Pin");
        ((FontIcon)root.FindName("PinIcon")).Glyph = pinned ? "\uE735" : "\uE734";
        var label = T(pinned ? "apps.unpin" : "apps.pin").Replace("{0}", app.Name);
        ToolTipService.SetToolTip(pin, label);
        AutomationProperties.SetName(pin, label);
    }
}
