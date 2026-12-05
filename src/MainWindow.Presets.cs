using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

// "Ready-made setups" on Home: one click sets several options at once.
public sealed partial class MainWindow
{
    // Keys every preset resets first, so presets never stack on top of each other.
    static readonly string[] PresetManagedKeys =
    {
        "max-size", "video-bit-rate", "max-fps", "show-touches", "stay-awake", "turn-screen-off",
        "always-on-top", "fullscreen", "no-control", "no-audio", "gamepad", AutoRecord,
    };

    // id, icon glyph, values to set
    static readonly (string Id, string Glyph, (string Key, string Value)[] Values)[] Presets =
    {
        ("present", "\uE7F4", new[] { ("show-touches", "1"), ("stay-awake", "1"), ("fullscreen", "1") }),
        ("tutorial", "\uE714", new[] { ("show-touches", "1"), ("stay-awake", "1"), (AutoRecord, "1") }),
        ("games", "\uE7FC", new[] { ("video-bit-rate", "16M"), ("stay-awake", "1"), ("fullscreen", "1"), ("gamepad", "uhid") }),
        ("private", "\uE72E", new[] { ("turn-screen-off", "1"), ("stay-awake", "1") }),
        ("watch", "\uE7B3", new[] { ("no-control", "1"), ("always-on-top", "1"), ("max-size", "1280"), ("video-bit-rate", "4M") }),
    };

    UIElement PresetsSection()
    {
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(Section(T("preset.title")));
        panel.Children.Add(Tx(T("preset.sub"), "Secondary"));

        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };

        for (int i = 0; i < Presets.Length; i++)
        {
            var preset = Presets[i];
            var title = T("preset." + preset.Id);
            var btn = IconButton(preset.Glyph, title);
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.Padding = new Thickness(12, 10, 12, 10);
            ToolTipService.SetToolTip(btn, T("preset." + preset.Id + ".d"));
            AutomationProperties.SetName(btn, title);
            btn.Click += (_, _) => ApplyPreset(preset.Id, title);
            grid.Children.Add(btn);
        }
        MakeResponsiveGrid(grid, w => w >= 600 ? 3 : w >= 460 ? 2 : 1);

        panel.Children.Add(new Border { Style = St("Card"), Child = grid });
        return panel;
    }

    void ApplyPreset(string id, string title)
    {
        var preset = Presets.First(p => p.Id == id);
        foreach (var k in PresetManagedKeys) Put(k, "");
        Put("video-source", "");
        Put("no-video", "");
        foreach (var (k, v) in preset.Values) Put(k, v);
        SaveState();
        ShowPage("home");
        ShowInfo(InfoBarSeverity.Success, string.Format(T("preset.ready"), title), T("preset.ready.d"));
    }
}
