using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Twindro.L;

namespace Twindro;

// The "Keyboard shortcuts" page: the useful scrcpy shortcuts for the phone window, in plain words.
public sealed partial class MainWindow
{
    // One shortcut: its text key (keys.r.<id>), the ways to do it, and whether it has a note (keys.r.<id>.n).
    // A way is a list of tokens: "MOD" is the shortcut key, "@x" is mouse text (keys.t.x), anything else is a key name.
    sealed record ShortcutRow(string Id, string[][] Ways, bool Note = false);

    static readonly (string Group, string? Foot, ShortcutRow[] Rows)[] ShortcutGroups =
    {
        ("phone", null, new[]
        {
            new ShortcutRow("home", new[] { new[] { "MOD", "H" }, new[] { "@mid" } }),
            new ShortcutRow("back", new[] { new[] { "MOD", "B" }, new[] { "@right" } }, Note: true),
            new ShortcutRow("recent", new[] { new[] { "MOD", "S" } }),
            new ShortcutRow("power", new[] { new[] { "MOD", "P" } }),
            new ShortcutRow("volup", new[] { new[] { "MOD", "↑" } }),
            new ShortcutRow("voldown", new[] { new[] { "MOD", "↓" } }),
            new ShortcutRow("rotate", new[] { new[] { "MOD", "R" } }),
            new ShortcutRow("scroff", new[] { new[] { "MOD", "O" } }),
            new ShortcutRow("scron", new[] { new[] { "MOD", "Shift", "O" } }),
        }),
        ("window", null, new[]
        {
            new ShortcutRow("full", new[] { new[] { "MOD", "F" }, new[] { "F11" } }),
            new ShortcutRow("actual", new[] { new[] { "MOD", "G" } }),
            new ShortcutRow("borders", new[] { new[] { "MOD", "W" }, new[] { "@dbl" } }),
            new ShortcutRow("rotpic", new[] { new[] { "MOD", "←" }, new[] { "MOD", "→" } }),
            new ShortcutRow("close", new[] { new[] { "MOD", "Q" } }),
        }),
        ("clip", "keys.g.clip.n", new[]
        {
            new ShortcutRow("copy", new[] { new[] { "MOD", "C" } }),
            new ShortcutRow("cut", new[] { new[] { "MOD", "X" } }),
            new ShortcutRow("paste", new[] { new[] { "MOD", "V" } }),
            new ShortcutRow("type", new[] { new[] { "MOD", "Shift", "V" } }),
        }),
        ("notif", null, new[]
        {
            new ShortcutRow("notif", new[] { new[] { "MOD", "N" } }),
            new ShortcutRow("quick", new[] { new[] { "MOD", "N", "N" } }, Note: true),
            new ShortcutRow("notifoff", new[] { new[] { "MOD", "Shift", "N" } }),
        }),
        ("mouse", null, new[]
        {
            new ShortcutRow("pinch", new[] { new[] { "Ctrl", "@drag" } }),
            new ShortcutRow("apk", Array.Empty<string[]>()),
            new ShortcutRow("file", Array.Empty<string[]>()),
        }),
        ("cam", null, new[]
        {
            new ShortcutRow("torchon", new[] { new[] { "MOD", "T" } }),
            new ShortcutRow("torchoff", new[] { new[] { "MOD", "Shift", "T" } }),
            new ShortcutRow("zoomin", new[] { new[] { "MOD", "↑" } }),
            new ShortcutRow("zoomout", new[] { new[] { "MOD", "↓" } }),
        }),
    };

    /// <summary>The shortcut key as the user knows it, from the "shortcut-mod" option (empty = scrcpy's default).</summary>
    string ShortcutModLabel()
    {
        var first = S("shortcut-mod").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
        return first switch
        {
            "lctrl" => "Left Ctrl",
            "rctrl" => "Right Ctrl",
            "lalt" => "Left Alt",
            "ralt" => "Right Alt",
            "lsuper" => "Left Windows",
            "rsuper" => "Right Windows",
            _ => "Alt",
        };
    }

    UIElement ShortcutsPage()
    {
        var mod = ShortcutModLabel();
        // Key names stay left-to-right inside Arabic sentences.
        var modText = Ar ? "⁦" + mod + "⁩" : mod;

        var sub = string.Format(T("keys.sub"), modText);
        if (S("shortcut-mod").Trim().Length == 0) sub += " " + T("keys.sub.win");
        var p = PagePanel(T("keys.title"), sub);
        p.Children.Add(Tx(string.Format(T("keys.sub2"), modText), "Secondary"));

        var opt = Options.All.FirstOrDefault(o => o.Flag == "shortcut-mod");
        var where = string.Join(" > ", T("nav.all"), T("cat.input"), opt?.Title ?? "shortcut-mod");
        p.Children.Add(Tx(string.Format(T("keys.change"), where), "Secondary"));

        foreach (var (group, foot, rows) in ShortcutGroups)
        {
            p.Children.Add(Section(T("keys.g." + group)));
            p.Children.Add(ShortcutCard(rows, foot, mod, modText));
        }
        return p;
    }

    Border ShortcutCard(ShortcutRow[] rows, string? footKey, string mod, string modText)
    {
        var g = new Grid { ColumnSpacing = 16, RowSpacing = 14 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var texts = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(Tx(T("keys.r." + row.Id), "BodyTextBlockStyle"));
            if (row.Note) texts.Children.Add(Tx(string.Format(T("keys.r." + row.Id + ".n"), modText), "Secondary"));
            Grid.SetRow(texts, i);
            if (row.Ways.Length == 0) Grid.SetColumnSpan(texts, 2);
            g.Children.Add(texts);

            if (row.Ways.Length == 0) continue;
            var ways = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
            for (int w = 0; w < row.Ways.Length; w++)
            {
                if (w > 0) ways.Children.Add(new TextBlock { Text = T("keys.or"), Style = St("Secondary"), VerticalAlignment = VerticalAlignment.Center });
                ways.Children.Add(KeyCombo(row.Ways[w], mod));
            }
            Grid.SetRow(ways, i);
            Grid.SetColumn(ways, 1);
            g.Children.Add(ways);
        }

        if (footKey == null) return new Border { Style = St("Card"), Child = g };
        var all = new StackPanel { Spacing = 12 };
        all.Children.Add(g);
        all.Children.Add(Tx(T(footKey), "Secondary"));
        return new Border { Style = St("Card"), Child = all };
    }

    /// <summary>One way of doing a shortcut: keycaps joined with "+", mouse words as plain text.</summary>
    static StackPanel KeyCombo(string[] tokens, string mod)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < tokens.Length; i++)
        {
            if (i > 0) sp.Children.Add(new TextBlock { Text = "+", Style = St("Secondary"), VerticalAlignment = VerticalAlignment.Center });
            var t = tokens[i];
            if (t.StartsWith('@'))
            {
                sp.Children.Add(new TextBlock { Text = T("keys.t." + t[1..]), Style = St("BodyTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
                continue;
            }
            sp.Children.Add(KeyCap(t == "MOD" ? mod : t));
        }
        return sp;
    }

    static Border KeyCap(string text) => new()
    {
        BorderThickness = new Thickness(1),
        BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
        Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["ControlFillColorDefaultBrush"],
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 2, 6, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text, Style = St("Mono"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center,
        },
    };
}
