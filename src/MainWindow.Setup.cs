using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

// The "How to connect" guide: steps for turning on USB debugging, with a live phone status on top.
public sealed partial class MainWindow
{
    bool _setupSeen;                                   // the guide has been offered once (first run)
    Border? _setupStatusHost;                          // holds the live status card; only its child is rebuilt
    Microsoft.UI.Dispatching.DispatcherQueueTimer? _setupTimer;
    bool _setupPolling;

    // =====================================================================  first run

    /// <summary>Looks for phones once at startup; on the very first run with no ready phone, opens the guide.</summary>
    async Task InitialRefreshAsync()
    {
        try
        {
            await RefreshDevicesAsync();
            if (!_devices.Any(d => d.Status == "device") && _wifiAddress.Length > 0)
                await ReconnectWifiAsync(quiet: true);
            if (_setupSeen) return;
            if (!_devices.Any(d => d.Status == "device")) Go("setup");
            _setupSeen = true;
            SaveState();
        }
        catch { /* the first-run hint must never stop the app */ }
    }

    // =====================================================================  page

    UIElement SetupPage()
    {
        var p = PagePanel(T("setup.title"), T("setup.sub"));

        _setupStatusHost = new Border { Child = SetupStatusCard() };
        p.Children.Add(_setupStatusHost);

        string[] glyphs = { "1", "2", "3", "4" };
        for (int i = 0; i < glyphs.Length; i++)
            p.Children.Add(SetupStep(glyphs[i], T($"setup.s{i + 1}"), T($"setup.s{i + 1}.d")));

        var wifiBtn = new Button { Content = T("wifi.open") };
        wifiBtn.Click += async (_, _) => await ShowWirelessDialogAsync();
        p.Children.Add(Card("", T("wifi.card"), T("wifi.card.d"), wifiBtn));

        var tips = new StackPanel { Spacing = 8, Padding = new Thickness(4, 4, 4, 4) };
        for (int i = 1; i <= 5; i++) tips.Children.Add(Tx("•  " + T("setup.tip" + i), "BodyTextBlockStyle"));
        var exp = new Expander
        {
            Header = new TextBlock { Text = T("setup.tips"), Style = St("BodyTextBlockStyle"), Margin = new Thickness(0, 10, 0, 10) },
            Content = tips,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0),
        };
        p.Children.Add(exp);

        StartSetupPolling();
        return p;
    }

    /// <summary>The status card for the selected phone (same device choice as UpdateStatus).</summary>
    Border SetupStatusCard()
    {
        if (_devices.Count == 0)
            return Card("", T("setup.none"), T("setup.none.d"), null);

        var d = _devices.FirstOrDefault(x => x.Serial == _serial) ?? _devices[0];
        switch (d.Status)
        {
            case "device":
                var start = new Button { Content = T("start"), Style = St("AccentButtonStyle"), MinWidth = 120 };
                start.Click += async (_, _) => await StartAsync();
                return Card("", T("setup.ready") + ": " + d.Name, null, start);
            case "unauthorized":
                return Card("", T("setup.unauth"), T("setup.unauth.d"), null);
            default:
                return Card("", T("setup.offline"), T("setup.offline.d"), null);
        }
    }

    void UpdateSetupStatus()
    {
        if (_page == "setup" && _setupStatusHost != null) _setupStatusHost.Child = SetupStatusCard();
    }

    /// <summary>A numbered step: a round number badge, a title and the instructions.</summary>
    static Border SetupStep(string number, string title, string desc)
    {
        var g = new Grid { ColumnSpacing = 16 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(16), VerticalAlignment = VerticalAlignment.Top,
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["AccentFillColorDefaultBrush"],
            Child = new TextBlock
            {
                Text = number, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"],
            },
        };
        g.Children.Add(badge);

        var texts = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(Tx(title, "BodyStrongTextBlockStyle"));
        texts.Children.Add(Tx(desc, "Secondary"));
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);
        return new Border { Style = St("Card"), Child = g };
    }

    // =====================================================================  live polling

    void StartSetupPolling()
    {
        _setupTimer?.Stop();
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromSeconds(2);
        t.IsRepeating = true;
        t.Tick += async (_, _) =>
        {
            if (_page != "setup") { t.Stop(); return; }
            if (_setupPolling) return;
            _setupPolling = true;
            try { await RefreshDevicesAsync(quiet: true); }
            finally { _setupPolling = false; }
        };
        _setupTimer = t;
        t.Start();
    }
}
