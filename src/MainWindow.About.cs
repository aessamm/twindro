using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using static Twindro.L;

namespace Twindro;

// The About page and the update UI. Same style as the other pages: built in code, rebuilt with the language.
public sealed partial class MainWindow
{
    const string LrM = "‎"; // keeps Latin names/versions in order inside Arabic text

    // ---- update state that outlives the About page (the page is rebuilt on every visit)
    UpdateResult? _update;       // last result that found a newer version
    bool _autoCheck = true;
    DateTime _lastUpdateCheck;   // UTC
    bool _checking, _downloading;
    CancellationTokenSource? _dlCts;

    // =====================================================================  startup check

    /// <summary>Silent check at most once a day. Only a found update is shown; failures are never shown.</summary>
    async Task SilentUpdateCheckAsync()
    {
        try
        {
            if (!_autoCheck || Updater.IsStoreManaged || !Updater.IsConfigured || _checking || _downloading) return;
            var since = DateTime.UtcNow - _lastUpdateCheck;
            if (since >= TimeSpan.Zero && since < TimeSpan.FromHours(24)) return;

            var r = await Updater.CheckAsync();
            if (r.Status is UpdateState.Failed or UpdateState.NotConfigured or UpdateState.StoreManaged) return;
            _lastUpdateCheck = DateTime.UtcNow;
            SaveState();
            if (r.Status != UpdateState.UpdateAvailable) return;
            _update = r;
            ShowInfo(InfoBarSeverity.Informational, T("upd.found"), LrM + "v" + r.Version + LrM, T("upd.view"), () => Go("about"));
        }
        catch { /* a silent check must never bother the user */ }
    }

    // =====================================================================  About page

    UIElement AboutPage()
    {
        var p = PagePanel(T("about.title"), null);
        p.Children.Add(AboutHeader());
        p.Children.Add(UpdatesCard());
        p.Children.Add(ScrcpyCard());
        p.Children.Add(ComponentsCard());
        var dev = DeveloperCard();
        if (dev != null) p.Children.Add(dev);
        var note = Tx(T("about.disclaimer"), "Secondary");
        note.Margin = new Thickness(2, 12, 0, 0);
        p.Children.Add(note);
        return p;
    }

    static UIElement AboutHeader()
    {
        var g = new Grid { ColumnSpacing = 18, Margin = new Thickness(0, 4, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (ImageIconPath is string headerIcon)
            g.Children.Add(new Image { Source = new BitmapImage(new Uri(headerIcon)) { DecodePixelWidth = 128 }, Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Center });
        var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Tx(AppInfo.Name, "SubtitleTextBlockStyle"));
        texts.Children.Add(LabelValue(T("about.version"), AppInfo.Version, "BodyTextBlockStyle"));
        var desc = Tx(T("about.desc"), "SecondaryBody");
        desc.Margin = new Thickness(0, 4, 0, 0);
        texts.Children.Add(desc);
        texts.Children.Add(Tx(T("about.mit"), "SecondaryBody"));
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        return g;
    }

    /// <summary>"Label value" with the value (a version number, a file name…) kept left-to-right.</summary>
    static StackPanel LabelValue(string label, string value, string style = "Secondary")
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new TextBlock { Text = label, Style = St(style) });
        sp.Children.Add(new TextBlock { Text = value, Style = St(style), FlowDirection = FlowDirection.LeftToRight, IsTextSelectionEnabled = true });
        return sp;
    }

    /// <summary>Adds more rows under a Card's header row (Card itself only has room for one control).</summary>
    static Border Extend(Border card, params UIElement[] rows)
    {
        var head = card.Child;
        card.Child = null;
        var sp = new StackPanel { Spacing = 12 };
        sp.Children.Add(head);
        foreach (var r in rows) sp.Children.Add(r);
        card.Child = sp;
        return card;
    }

    static StackPanel ButtonRow(params Button[] buttons)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in buttons) sp.Children.Add(b);
        return sp;
    }

    static Button LinkButton(string glyph, string text, string target)
    {
        var b = IconButton(glyph, text);
        b.Click += (_, _) => OpenUrl(target);
        return b;
    }

    // ---- updates

    static string FailText(FailReason r, string detail) => r switch
    {
        FailReason.NoReleases => T("upd.fail.none"),
        FailReason.RateLimited => T("upd.fail.rate"),
        FailReason.Timeout => T("upd.fail.timeout"),
        FailReason.BadResponse => T("upd.fail.parse"),
        FailReason.Http => T("upd.fail.http") + (detail.Length > 0 ? " (" + detail + ")" : ""),
        FailReason.Download => T("upd.fail.download"),
        FailReason.Verify => T("upd.fail.verify"),
        FailReason.UntrustedUrl => T("upd.fail.url"),
        FailReason.Start => T("upd.fail.start"),
        _ => T("upd.fail.net"),
    };

    /// <summary>Where "Open download page" goes: the release page if it is on github.com, else the repo's releases.</summary>
    static string? ReleasePageUrl(UpdateResult r)
    {
        if (r.PageUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) return r.PageUrl;
        return AppInfo.ReleasesUrl.Length > 0 ? AppInfo.ReleasesUrl : null;
    }

    static string TrimNotes(string body)
    {
        var s = body.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return s.Length > 1500 ? s[..1500].TrimEnd() + "…" : s;
    }

    Border UpdatesCard()
    {
        bool store = Updater.IsStoreManaged;

        var ring = new ProgressRing { IsActive = false, Width = 20, Height = 20, Visibility = Visibility.Collapsed };
        var check = new Button { Content = T("upd.check") };
        var checkPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        checkPanel.Children.Add(ring);
        checkPanel.Children.Add(check);

        var status = Tx("", "Secondary");
        status.IsTextSelectionEnabled = true;

        // release notes
        var notes = new TextBlock { Style = St("Secondary"), IsTextSelectionEnabled = true, FlowDirection = FlowDirection.LeftToRight };
        var notesBox = new ScrollViewer { Content = notes, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FlowDirection = FlowDirection.LeftToRight, Padding = new Thickness(0, 0, 12, 0) };
        var notesPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        notesPanel.Children.Add(Tx(T("upd.notes"), "BodyStrongTextBlockStyle"));
        notesPanel.Children.Add(notesBox);

        // install / open page + download progress
        var install = new Button { Style = St("AccentButtonStyle") };
        var cancel = new Button { Content = T("cancel"), Visibility = Visibility.Collapsed };
        var bar = new ProgressBar { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
        var pct = new TextBlock { Style = St("Secondary"), VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        var progressRow = new Grid { ColumnSpacing = 12, Visibility = Visibility.Collapsed };
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        progressRow.Children.Add(bar);
        Grid.SetColumn(pct, 1);
        progressRow.Children.Add(pct);
        var actionPanel = new StackPanel { Spacing = 10, Visibility = Visibility.Collapsed };
        actionPanel.Children.Add(ButtonRow(install, cancel));
        actionPanel.Children.Add(progressRow);

        void Render(UpdateResult? r)
        {
            notesPanel.Visibility = actionPanel.Visibility = Visibility.Collapsed;
            if (r == null) { status.Text = ""; return; }
            switch (r.Status)
            {
                case UpdateState.StoreManaged: status.Text = T("upd.store"); break;
                case UpdateState.NotConfigured: status.Text = T("upd.notconfigured"); break;
                case UpdateState.UpToDate: status.Text = T("upd.uptodate"); break;
                case UpdateState.Failed: status.Text = FailText(r.Reason, r.Detail); break;
                case UpdateState.UpdateAvailable:
                {
                    var text = new StringBuilder(T("upd.available")).Append(": ").Append(LrM).Append('v').Append(r.Version).Append(LrM);
                    if (r.Published is { } d) text.Append(" · ").Append(T("upd.published")).Append(' ').Append(LrM).Append(d.ToLocalTime().ToString("yyyy-MM-dd")).Append(LrM);
                    status.Text = text.ToString();
                    var n = TrimNotes(r.Notes);
                    if (n.Length > 0) { notes.Text = n; notesPanel.Visibility = Visibility.Visible; }
                    install.Content = T(r.Installer != null ? "upd.install" : "upd.openpage");
                    if (r.Installer != null || ReleasePageUrl(r) != null) actionPanel.Visibility = Visibility.Visible;
                    break;
                }
            }
        }

        void SetBusy(bool downloading)
        {
            install.IsEnabled = !downloading;
            check.IsEnabled = !downloading;
            cancel.Visibility = progressRow.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
            if (downloading) { bar.Value = 0; bar.IsIndeterminate = false; pct.Text = "0%"; }
        }

        check.Click += async (_, _) =>
        {
            if (_checking || _downloading) return;
            _checking = true;
            check.IsEnabled = false;
            ring.Visibility = Visibility.Visible;
            ring.IsActive = true;
            notesPanel.Visibility = actionPanel.Visibility = Visibility.Collapsed;
            status.Text = T("upd.checking");
            UpdateResult r;
            try { r = await Updater.CheckAsync(); }
            catch { r = UpdateResult.Fail(FailReason.Network); }
            _checking = false;
            check.IsEnabled = true;
            ring.IsActive = false;
            ring.Visibility = Visibility.Collapsed;
            if (r.Status is UpdateState.UpToDate or UpdateState.UpdateAvailable) { _lastUpdateCheck = DateTime.UtcNow; SaveState(); }
            _update = r.Status == UpdateState.UpdateAvailable ? r : null;
            Render(r);
        };

        install.Click += async (_, _) =>
        {
            var r = _update;
            if (r == null || _downloading || _checking) return;
            if (r.Installer == null)
            {
                if (ReleasePageUrl(r) is { } page) OpenUrl(page);
                return;
            }
            _downloading = true;
            SetBusy(true);
            var cts = _dlCts = new CancellationTokenSource();
            var progress = new Progress<double>(v =>
            {
                if (v < 0) { bar.IsIndeterminate = true; return; }
                bar.IsIndeterminate = false;
                bar.Value = v * 100;
                pct.Text = (int)(v * 100) + "%";
            });
            DownloadResult res;
            try { res = await Updater.DownloadAndRunAsync(r.Installer, progress, cts.Token); }
            catch (Exception ex) { res = DownloadResult.Fail(FailReason.Download, ex.Message); }
            _dlCts = null;
            cts.Dispose();
            _downloading = false;
            SetBusy(false);
            if (res.Started) { await ExitForUpdateAsync(); return; }
            if (res.Cancelled) return;
            ShowInfo(InfoBarSeverity.Error, T("upd.fail.title"), FailText(res.Reason, res.Detail),
                ReleasePageUrl(r) != null ? T("upd.openpage") : null, () => { if (ReleasePageUrl(r) is { } page) OpenUrl(page); });
        };

        cancel.Click += (_, _) => { try { _dlCts?.Cancel(); } catch { } };

        var card = Card("", T("upd.title"), null, store ? null : checkPanel);
        var rows = new List<UIElement> { LabelValue(T("about.version"), AppInfo.Version), status, notesPanel, actionPanel };
        if (!store)
        {
            var auto = new Grid { ColumnSpacing = 12 };
            auto.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            auto.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = Tx(T("upd.auto"), "BodyTextBlockStyle");
            label.VerticalAlignment = VerticalAlignment.Center;
            auto.Children.Add(label);
            var sw = Toggle(_autoCheck, v => { _autoCheck = v; SaveState(); });
            Grid.SetColumn(sw, 1);
            auto.Children.Add(sw);
            rows.Add(auto);
        }

        // Starting point: Store note, or the last result that found an update, or the "not published yet" note.
        if (store) Render(UpdateResult.Of(UpdateState.StoreManaged));
        else if (_update != null) Render(_update);
        else if (!Updater.IsConfigured) Render(UpdateResult.Of(UpdateState.NotConfigured));
        return Extend(card, rows.ToArray());
    }

    /// <summary>The installer is running; close the app so it can replace the files.</summary>
    async Task ExitForUpdateAsync()
    {
        try
        {
            SaveState();
            await StopAsync();
        }
        catch { }
        try { Close(); } catch { }
    }

    // ---- built on scrcpy

    Border ScrcpyCard()
    {
        var ver = LabelValue(T("about.scrcpy.ver"), "");
        ver.Visibility = Visibility.Collapsed;
        var verText = (TextBlock)ver.Children[1];
        _ = ShowScrcpyVersionAsync(ver, verText);

        var card = Card("", T("about.scrcpy.title"), T("about.scrcpy.d"), null);
        return Extend(card, ver, ButtonRow(LinkButton("", T("about.scrcpy.site"), ProjectUrl)));
    }

    async Task ShowScrcpyVersionAsync(UIElement row, TextBlock value)
    {
        var v = await ScrcpyVersionAsync();
        if (string.IsNullOrEmpty(v)) return;
        // "scrcpy 5.0.1 <https://…>" -> "5.0.1"
        var m = System.Text.RegularExpressions.Regex.Match(v, @"\d+(\.\d+)+");
        value.Text = m.Success ? m.Value : v;
        row.Visibility = Visibility.Visible;
    }

    /// <summary>First line printed by "scrcpy --version", or null if it cannot be run.</summary>
    async Task<string?> ScrcpyVersionAsync()
    {
        Process? proc = null;
        try
        {
            var exe = _scrcpyPath;
            if (!File.Exists(exe)) return null;
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            psi.ArgumentList.Add("--version");
            proc = Process.Start(psi);
            if (proc == null) return null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var err = proc.StandardError.ReadToEndAsync(cts.Token); // drained so the process can never block on it
            var output = await proc.StandardOutput.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            try { await err; } catch { }
            return output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        }
        catch
        {
            try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
            return null;
        }
        finally { proc?.Dispose(); }
    }

    // ---- open-source components

    Border ComponentsCard()
    {
        var comps = new (string Name, string Licence)[]
        {
            ("Twindro", "MIT"),
            ("scrcpy", "Apache-2.0"),
            ("Android Debug Bridge (adb)", "Apache-2.0"),
            ("SDL", "zlib"),
            ("FFmpeg", "LGPL 2.1+"),
            ("libusb", "LGPL 2.1"),
            ("Windows App SDK / WinUI", "MIT"),
            (".NET", "MIT"),
        };
        var list = new StackPanel { Spacing = 6 };
        foreach (var (name, licence) in comps)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock { Text = LrM + name, Style = St("BodyTextBlockStyle"), TextWrapping = TextWrapping.Wrap });
            var lic = new TextBlock { Text = licence, Style = St("Secondary"), FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(lic, 1);
            row.Children.Add(lic);
            list.Children.Add(row);
        }

        var rows = new List<UIElement> { list };
        var notices = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        var scrcpyLicence = Path.Combine(AppContext.BaseDirectory, "scrcpy", "LICENSE.txt");
        var ownLicence = Path.Combine(AppContext.BaseDirectory, "LICENSE.txt");
        var buttons = new List<Button>();
        if (File.Exists(ownLicence)) buttons.Add(LinkButton("", T("about.mit.btn"), ownLicence));
        if (File.Exists(notices)) buttons.Add(LinkButton("", T("about.notices"), notices));
        if (File.Exists(scrcpyLicence)) buttons.Add(LinkButton("", T("about.licence"), scrcpyLicence));
        if (buttons.Count > 0) rows.Add(ButtonRow(buttons.ToArray()));

        return Extend(Card("", T("about.oss.title"), T("about.oss.d"), null), rows.ToArray());
    }

    // ---- developer (hidden when the constants are empty)

    Border? DeveloperCard()
    {
        var buttons = new List<Button>();
        if (IsWebUrl(AppInfo.Website)) buttons.Add(LinkButton("", T("about.web"), AppInfo.Website));
        if (IsWebUrl(AppInfo.RepoUrl)) buttons.Add(LinkButton("", T("about.repo"), AppInfo.RepoUrl));
        if (IsWebUrl(AppInfo.IssuesUrl)) buttons.Add(LinkButton("", T("about.report"), AppInfo.IssuesUrl));
        if (AppInfo.Developer.Length == 0 && buttons.Count == 0) return null;

        var card = Card("", T("about.dev"), AppInfo.Developer.Length > 0 ? AppInfo.Developer : null, null);
        return buttons.Count > 0 ? Extend(card, ButtonRow(buttons.ToArray())) : card;
    }

    static bool IsWebUrl(string u) => u.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
}
