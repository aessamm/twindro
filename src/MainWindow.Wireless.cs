using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

// "Connect without a cable": Android 11+ wireless debugging (adb pair + adb connect).
public sealed partial class MainWindow
{
    string _wifiAddress = "";   // last address that connected; the port changes whenever Wireless debugging is turned on again

    static readonly Regex HostPort = new(@"^[^\s:]+:\d{1,5}$", RegexOptions.Compiled);
    static readonly Regex PairCode = new(@"^\d{6}$", RegexOptions.Compiled);
    static readonly Regex BareHost = new(@"^[^\s:]+:?$", RegexOptions.Compiled);

    // =====================================================================  adb steps

    async Task<(bool Ok, string Last)> AdbPairAsync(string address, string code)
    {
        var (_, output) = await RunAdbAsync(new[] { "pair", address, code }, forDevice: false);
        return (output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase), LastLine(output));
    }

    /// <summary>adb connect can exit 0 on failure, so the text decides.</summary>
    async Task<(bool Ok, string Last)> AdbConnectAsync(string address)
    {
        var (_, output) = await RunAdbAsync(new[] { "connect", address }, forDevice: false);
        bool ok = output.Contains("connected to", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("failed", StringComparison.OrdinalIgnoreCase)
                  && !output.Contains("cannot", StringComparison.OrdinalIgnoreCase);
        return (ok, LastLine(output));
    }

    /// <summary>
    /// Android 11+ announces the real connection port over mDNS; adb may have connected by itself already.
    /// Returns "host:port" of the _adb-tls-connect entry for <paramref name="ip"/> (or the only entry when ip is empty).
    /// </summary>
    async Task<(string Address, string Serial)?> FindWifiConnectAddressAsync(string ip)
    {
        var (_, output) = await RunAdbAsync(new[] { "mdns", "services" }, forDevice: false);
        var found = new List<(string Address, string Serial)>();
        foreach (var line in output.Split('\n'))
        {
            if (!line.Contains("_adb-tls-connect._tcp", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !HostPort.IsMatch(parts[^1])) continue;
            // adb lists a phone it connected to by itself as "<instance>._adb-tls-connect._tcp".
            found.Add((parts[^1], parts[0] + "._adb-tls-connect._tcp"));
        }
        if (ip.Length == 0) return found.Count == 1 ? found[0] : null;
        foreach (var f in found) if (f.Address[..f.Address.LastIndexOf(':')] == ip) return f;
        return null;
    }

    /// <summary>mDNS can lag behind pairing, so look a few times.</summary>
    async Task<(string Address, string Serial)?> FindWifiConnectAddressAsync(string ip, int tries)
    {
        for (int i = 0; i < tries; i++)
        {
            if (i > 0) await Task.Delay(1000);
            var a = await FindWifiConnectAddressAsync(ip);
            if (a != null) return a;
        }
        return null;
    }

    /// <summary>Remembers the address, refreshes the phone list and selects the new phone (by serial when adb lists it under its mDNS name).</summary>
    async Task AfterWifiConnectedAsync(string address, string? serial = null)
    {
        _wifiAddress = address;
        SaveState();
        await RefreshDevicesAsync();
        var target = serial ?? address;
        if (_devices.Any(d => d.Serial == target))
        {
            _serial = target;
            SaveState();
            UpdateRunState();
            if (_page == "home") ShowPage("home");
        }
    }

    // =====================================================================  reconnect

    async Task ReconnectWifiAsync(bool quiet)
    {
        if (_wifiAddress.Length == 0) return;
        var address = _wifiAddress;
        var (ok, _) = await AdbConnectAsync(address);
        if (ok)
        {
            await AfterWifiConnectedAsync(address);
            if (!quiet) ShowInfo(InfoBarSeverity.Success, T("wifi.ok"), address);
            return;
        }
        if (!quiet)
            ShowInfo(InfoBarSeverity.Warning, T("wifi.rc.fail"), T("wifi.rc.fail.d"),
                T("wifi.title"), () => _ = ShowWirelessDialogAsync());
    }

    // =====================================================================  dialog

    async Task ShowWirelessDialogAsync()
    {
        TextBox Box(string header, string placeholder, string text = "") => new()
        {
            // Marked as an example so the placeholder is not mistaken for a value that is already filled in.
            Header = header, PlaceholderText = (Ar ? "مثال: " : "e.g. ") + placeholder, Text = text,
            FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var pairAddr = Box(T("wifi.pairaddr"), "192.168.1.5:37000");
        var pairCode = Box(T("wifi.paircode"), "123456");
        var connAddr = Box(T("wifi.connaddr"), "192.168.1.5:41000", _wifiAddress);
        // The boxes are left-to-right, so keep their text left-aligned in Arabic too.
        foreach (var b in new[] { pairAddr, pairCode, connAddr }) b.HorizontalContentAlignment = HorizontalAlignment.Left;

        var problem = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
        };

        // Typing the pairing address fills in the same IP for the connection box; only the port is left to type.
        pairAddr.TextChanged += (_, _) =>
        {
            var pa = pairAddr.Text.Trim();
            int colon = pa.IndexOf(':');
            if (colon <= 0) return;
            var ip = pa[..colon];
            var cur = connAddr.Text.Trim();
            if (cur.Length == 0 || (BareHost.IsMatch(cur) && cur.TrimEnd(':') != ip))
            {
                connAddr.Text = ip + ":";
                connAddr.SelectionStart = connAddr.Text.Length;
            }
        };

        var body = new StackPanel { Spacing = 10, MinWidth = 380 };
        body.Children.Add(Tx(T("wifi.intro"), "Secondary"));
        body.Children.Add(Tx(T("wifi.step1"), "BodyTextBlockStyle"));
        body.Children.Add(Tx(T("wifi.step2"), "BodyTextBlockStyle"));
        body.Children.Add(pairAddr);
        body.Children.Add(pairCode);
        body.Children.Add(Tx(T("wifi.paired"), "Secondary"));
        body.Children.Add(Tx(T("wifi.step3"), "BodyTextBlockStyle"));
        body.Children.Add(connAddr);
        body.Children.Add(problem);

        var dlg = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme,
            FlowDirection = Root.FlowDirection,
            Title = T("wifi.title"),
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = T("wifi.connect"),
            CloseButtonText = T("cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        string connected = "";
        void Fail(string message, string? hint = null)
        {
            problem.Text = hint == null ? message : message + "\n" + hint;
            problem.Visibility = Visibility.Visible;
        }

        dlg.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true; // stays open unless everything below succeeds
            try
            {
                problem.Visibility = Visibility.Collapsed;
                var pa = pairAddr.Text.Trim();
                var code = pairCode.Text.Trim();
                var ca = connAddr.Text.Trim();

                bool pairing = pa.Length > 0;
                if (pairing && !HostPort.IsMatch(pa)) { Fail(T("wifi.err.pairaddr")); return; }
                if (pairing && !PairCode.IsMatch(code)) { Fail(T("wifi.err.code")); return; }
                // Only the IP was auto-filled from the pairing address: the port is found by itself.
                if (pairing && BareHost.IsMatch(ca)) ca = "";
                if ((!pairing || ca.Length > 0) && !HostPort.IsMatch(ca)) { Fail(T("wifi.err.addr")); return; }

                dlg.IsPrimaryButtonEnabled = false;

                if (pairing)
                {
                    dlg.PrimaryButtonText = T("wifi.pairing");
                    var (paired, last) = await AdbPairAsync(pa, code);
                    if (!paired)
                    {
                        Fail(last.Length > 0 ? last : T("wifi.fail.pair"), T("wifi.hint.pair"));
                        return;
                    }
                }

                dlg.PrimaryButtonText = T("wifi.connecting");
                var ip = (pairing ? pa : ca)[..(pairing ? pa : ca).LastIndexOf(':')];
                (string Address, string Serial)? mdns = null;
                if (ca.Length == 0)
                {
                    mdns = await FindWifiConnectAddressAsync(ip, 5);
                    if (mdns == null) { Fail(T("wifi.fail.noaddr"), T("wifi.hint.connect")); return; }
                    ca = mdns.Value.Address;
                    connAddr.Text = ca;
                }
                else if (pairing) mdns = await FindWifiConnectAddressAsync(ip);

                // After pairing, adb often connects by itself under the phone's mDNS name. Use that entry
                // instead of adding a second one for the same phone.
                bool ok = false;
                string lastLine = "";
                string? listed = null;
                async Task<bool> AlreadyListedAsync()
                {
                    if (mdns == null) return false;
                    await RefreshDevicesAsync(quiet: true);
                    if (!_devices.Any(d => d.Status == "device" && d.Serial == mdns.Value.Serial)) return false;
                    listed = mdns.Value.Serial;
                    ca = mdns.Value.Address;
                    return true;
                }

                ok = await AlreadyListedAsync();
                if (!ok) (ok, lastLine) = await AdbConnectAsync(ca);
                if (!ok)
                {
                    // The typed port may be the wrong one: try what the phone announces itself.
                    mdns ??= await FindWifiConnectAddressAsync(ip);
                    ok = await AlreadyListedAsync();
                    if (!ok && mdns != null && mdns.Value.Address != ca)
                    {
                        (ok, lastLine) = await AdbConnectAsync(mdns.Value.Address);
                        if (ok) ca = mdns.Value.Address;
                    }
                }

                if (!ok)
                {
                    Fail(lastLine.Length > 0 ? lastLine : T("wifi.fail.connect"), T("wifi.hint.connect"));
                    return;
                }

                await AfterWifiConnectedAsync(ca, listed);
                connected = ca;
                args.Cancel = false;
            }
            catch (Exception ex)
            {
                Log("[wifi] " + ex.Message);
                Fail(ex.Message);
            }
            finally
            {
                dlg.PrimaryButtonText = T("wifi.connect");
                dlg.IsPrimaryButtonEnabled = true;
                deferral.Complete();
            }
        };

        await dlg.ShowAsync();
        if (connected.Length == 0) return;

        ShowInfo(InfoBarSeverity.Success, T("wifi.ok"), connected);
        if (_page is "home" or "setup") ShowPage(_page);
    }
}
