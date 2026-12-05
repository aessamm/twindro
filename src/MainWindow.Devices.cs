using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

/// <summary>Several phones at once: which scrcpy process belongs to which phone, and unique phone names.</summary>
public sealed partial class MainWindow
{
    /// <summary>Key = the serial passed with --serial ("" when none was); Serial = the phone it was started for ("" when none); IsApp = a Phone apps window rather than the phone screen.</summary>
    sealed record Session(string Key, string Serial, Process Proc, bool IsApp = false);

    Border? _devCard;
    StackPanel? _homePanel;   // the Home page panel that holds _devCard

    static bool Alive(Process p)
    {
        try { return !p.HasExited; } catch { return false; }
    }

    DeviceItem? SelectedDevice => _devices.FirstOrDefault(d => d.Serial == _serial) ?? _devices.FirstOrDefault();

    string SelectedSerial => SelectedDevice?.Serial ?? "";

    /// <summary>The serial BuildArgs passes with --serial: only when several phones are listed, otherwise "".</summary>
    string SelectedKey() => _devices.Count > 1 && _devices.Any(d => d.Serial == _serial) ? _serial : "";

    bool IsRunning => _sessions.Any(s => Alive(s.Proc));

    /// <summary>Any window (phone screen or app) of that phone is open: drives the running dot.</summary>
    bool IsDeviceRunning(string serial) => _sessions.Any(s => s.Serial == serial && Alive(s.Proc));

    /// <summary>The phone screen is showing. App windows do not count, so Start/Stop only reflects the main screen.</summary>
    bool IsSelectedRunning => _sessions.Any(s => s.Serial == SelectedSerial && !s.IsApp && Alive(s.Proc));

    /// <summary>Phones (other than the selected one) that have a session running.</summary>
    int OtherRunningCount() => _sessions.Where(s => Alive(s.Proc) && s.Serial != SelectedSerial).Select(s => s.Serial).Distinct().Count();

    /// <summary>ip:port, or the mDNS name adb uses after connecting by itself over Wi-Fi.</summary>
    static bool IsWifiSerial(string s) => s.Contains(':') || s.Contains("_adb-tls-connect", StringComparison.Ordinal);

    /// <summary>The model name, with (Wi-Fi) or (USB) added when two or more listed phones share it.</summary>
    string DisplayName(DeviceItem d)
    {
        if (_devices.Count(x => x.Name == d.Name) < 2) return d.Name;
        return d.Name + (IsWifiSerial(d.Serial) ? " (Wi-Fi)" : " (USB)");
    }

    /// <summary>DisplayName, led by a dot when a session for that phone is running.</summary>
    string DeviceLabel(DeviceItem d) => (IsDeviceRunning(d.Serial) ? "● " : "") + DisplayName(d);

    /// <summary>Rebuilds the Home device card in place so its running dots stay current.</summary>
    void RefreshDeviceCard()
    {
        if (_page != "home" || _homePanel == null || _devCard == null) return;
        int i = _homePanel.Children.IndexOf(_devCard);
        if (i < 0) return;
        _homePanel.Children.RemoveAt(i);
        _homePanel.Children.Insert(i, _devCard = DeviceCard());
    }
}
