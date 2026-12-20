using System.Globalization;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

/// <summary>Phone info on the Home card, and the options each phone remembers (keyed by its hardware serial).</summary>
public sealed partial class MainWindow
{
    sealed record PhoneInfo(string? Android, int? Battery, bool Charging, long? FreeGb, long? TotalGb);

    static readonly TimeSpan InfoTtl = TimeSpan.FromSeconds(60);

    readonly Dictionary<string, (DateTime At, PhoneInfo Info)> _phoneInfo = new(); // by adb serial
    readonly Dictionary<string, string> _hwSerial = new();                    // adb serial -> hardware serial, for this run
    readonly HashSet<string> _infoBusy = new();
    string _phoneKeyFor = ""; // the adb serial _phoneKey was taken from ("" = carried over from the last run)

    // =====================================================================  phone info

    string PhoneInfoText(string serial)
    {
        if (!_phoneInfo.TryGetValue(serial, out var e)) return "";
        var i = e.Info;
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(i.Android)) parts.Add(string.Format(T("info.android"), i.Android));
        if (i.Battery is int b) parts.Add(string.Format(T("info.battery"), b) + (i.Charging ? T("info.charging") : ""));
        if (i.FreeGb is long f && i.TotalGb is long t) parts.Add(string.Format(CultureInfo.CurrentCulture, T("info.storage"), f.ToString("N0"), t.ToString("N0")));
        return string.Join(" · ", parts);
    }

    /// <summary>Reads version, battery, storage and hardware serial of the selected ready phone with one quiet adb call. Silent on errors; cached for a minute.</summary>
    async Task RefreshPhoneInfoAsync()
    {
        var d = SelectedDevice;
        if (d == null || d.Status != "device") return;
        var serial = d.Serial;
        if (!await ReadPhoneInfoAsync(serial)) return;
        UpdatePanelInfo();

        if (SelectedSerial != serial) return; // the user picked another phone meanwhile
        if (ApplyPhoneKey() && (_page == "home" || _page == "all")) ShowPage(_page);
        else RefreshDeviceCard();
    }

    /// <summary>The adb read behind RefreshPhoneInfoAsync, for any phone. False when it did nothing (busy or still cached).</summary>
    async Task<bool> ReadPhoneInfoAsync(string serial)
    {
        if (serial.Length == 0 || _infoBusy.Contains(serial)) return false;
        if (_phoneInfo.TryGetValue(serial, out var cached) && DateTime.UtcNow - cached.At < InfoTtl) return false;
        _infoBusy.Add(serial);
        try
        {
            const string cmd = "echo R=$(getprop ro.build.version.release); echo H=$(getprop ro.serialno); "
                + "dumpsys battery | grep -E 'level|AC powered|USB powered|Wireless powered|status'; df -k /data | tail -1";
            var (code, output) = await RunAdbAsync(new[] { "shell", cmd }, quiet: true, serial: serial);
            var info = code == 0 ? ParsePhoneInfo(output, out var hw) : ParsePhoneInfo("", out hw);
            // Failed reads are cached too, so a phone that refuses is not asked again every 2 seconds.
            if (code == 0 || !_phoneInfo.ContainsKey(serial)) _phoneInfo[serial] = (DateTime.UtcNow, info);
            else _phoneInfo[serial] = (DateTime.UtcNow, _phoneInfo[serial].Info);
            if (code == 0) _hwSerial[serial] = hw.Length > 0 ? hw : "adb:" + serial;
        }
        catch { /* the info is a nicety: never bother the user */ }
        finally { _infoBusy.Remove(serial); }
        return true;
    }

    static PhoneInfo ParsePhoneInfo(string output, out string hw)
    {
        hw = "";
        string? android = null;
        int? battery = null, status = null;
        bool powered = false;
        long? free = null, total = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("R=")) { android = line[2..].Trim(); if (android.Length == 0) android = null; }
            else if (line.StartsWith("H="))
            {
                hw = line[2..].Trim();
                if (hw.Equals("unknown", StringComparison.OrdinalIgnoreCase)) hw = "";
            }
            else if (line.StartsWith("level:") && int.TryParse(line[6..].Trim(), out var lv) && lv is >= 0 and <= 100) battery = lv;
            else if (line.StartsWith("status:") && int.TryParse(line[7..].Trim(), out var st)) status = st;
            else if (line.EndsWith("powered: true")) powered = true;
            else if (line.StartsWith('/'))
            {
                // df: filesystem, 1K-blocks total, used, available, use%, mount. Counted from the end so a long name cannot shift them.
                var c = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (c.Length >= 5 && long.TryParse(c[^5], out var tk) && long.TryParse(c[^3], out var fk) && tk > 0)
                {
                    total = (long)Math.Round(tk / 1048576.0);
                    free = (long)Math.Round(fk / 1048576.0);
                }
            }
        }
        return new PhoneInfo(android, battery, powered || status == 2, free, total);
    }

    // =====================================================================  options per phone

    /// <summary>
    /// Makes the options in _s the selected phone's. The old phone's options are filed first; a phone seen for the first time keeps the
    /// current options. Returns true when the values changed so the page can be redrawn. Never throws.
    /// </summary>
    bool ApplyPhoneKey()
    {
        var d = SelectedDevice;
        if (d == null) return false;
        if (_hwSerial.TryGetValue(d.Serial, out var key)) return SwitchPhoneKey(key, d.Serial);
        // Another phone whose id is not read yet: stop filing changes under the previous phone.
        if (_phoneKey.Length > 0 && _phoneKeyFor.Length > 0 && d.Serial != _phoneKeyFor) SwitchPhoneKey("", d.Serial);
        return false;
    }

    bool SwitchPhoneKey(string key, string adbSerial)
    {
        _phoneKeyFor = adbSerial;
        if (key == _phoneKey) return false;
        if (_phoneKey.Length > 0) _phoneOpts[_phoneKey] = new(_s);
        _phoneKey = key;
        bool changed = false;
        if (key.Length > 0 && _phoneOpts.TryGetValue(key, out var saved))
        {
            changed = !saved.OrderBy(e => e.Key).SequenceEqual(_s.OrderBy(e => e.Key));
            _s.Clear();
            foreach (var (k, v) in saved) _s[k] = v;
        }
        SaveState(); // files the (possibly just loaded) options under the new key
        if (changed) RefreshDerived();
        return changed;
    }
}
