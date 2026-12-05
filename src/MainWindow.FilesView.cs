using System.Security.Cryptography;
using System.Text;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static Twindro.L;

namespace Twindro;

// Phone files, part 3: what files look like (types, icons, colours, thumbnails), the row and tile templates,
// the places pane, the details pane and the menus.
public sealed partial class MainWindow
{
    // =====================================================================  file types

    enum FKind { Folder, Image, Video, Audio, App, Doc, Archive, Other }

    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif" };
    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".3gp", ".m4v" };
    static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".aac", ".wav", ".ogg", ".opus", ".flac", ".amr" };
    static readonly HashSet<string> ApkExt = new(StringComparer.OrdinalIgnoreCase) { ".apk", ".apks", ".xapk" };
    static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".txt", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".rtf", ".csv", ".md" };
    static readonly HashSet<string> ArchiveExt = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2" };
    static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".log", ".md", ".csv", ".json", ".xml", ".html", ".htm", ".ini", ".cfg", ".conf", ".srt", ".yml", ".yaml", ".vcf", ".css" };

    // Files that Windows would run. A file taken from a phone must never start by itself.
    static readonly HashSet<string> ProgramExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".lnk", ".url", ".cpl", ".jar", ".reg", ".pif", ".appx", ".msix", ".application", ".dll",
    };

    static string SafeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "file" : name;
    }

    static FKind KindOf(FileEntry f)
    {
        if (f.IsDir) return FKind.Folder;
        var ext = Path.GetExtension(f.Name);
        if (ImageExt.Contains(ext)) return FKind.Image;
        if (VideoExt.Contains(ext)) return FKind.Video;
        if (AudioExt.Contains(ext)) return FKind.Audio;
        if (ApkExt.Contains(ext)) return FKind.App;
        if (DocExt.Contains(ext)) return FKind.Doc;
        if (ArchiveExt.Contains(ext)) return FKind.Archive;
        return FKind.Other;
    }

    static string KindGlyph(FKind k) => k switch
    {
        FKind.Folder => "",
        FKind.Image => "",
        FKind.Video => "",
        FKind.Audio => "",
        FKind.App => "",
        FKind.Doc => "",
        FKind.Archive => "",
        _ => "",
    };

    // Two palettes: the light one is darker so icons keep their contrast on a white background.
    static readonly Dictionary<(FKind, bool), SolidColorBrush> KindBrushes = new();

    static SolidColorBrush KindBrush(FKind k, bool dark)
    {
        if (KindBrushes.TryGetValue((k, dark), out var b)) return b;
        (byte r, byte g, byte bl) = (k, dark) switch
        {
            (FKind.Folder, true) => ((byte)0xFF, (byte)0xC8, (byte)0x3D),
            (FKind.Folder, false) => ((byte)0xB7, (byte)0x79, (byte)0x1F),
            (FKind.Image, true) => ((byte)0x2D, (byte)0xD4, (byte)0xBF),
            (FKind.Image, false) => ((byte)0x0F, (byte)0x76, (byte)0x6E),
            (FKind.Video, true) => ((byte)0xC0, (byte)0x84, (byte)0xFC),
            (FKind.Video, false) => ((byte)0x7E, (byte)0x22, (byte)0xCE),
            (FKind.Audio, true) => ((byte)0xFB, (byte)0x92, (byte)0x3C),
            (FKind.Audio, false) => ((byte)0xC2, (byte)0x41, (byte)0x0C),
            (FKind.App, true) => ((byte)0x4A, (byte)0xDE, (byte)0x80),
            (FKind.App, false) => ((byte)0x15, (byte)0x80, (byte)0x3D),
            (FKind.Doc, true) => ((byte)0x60, (byte)0xA5, (byte)0xFA),
            (FKind.Doc, false) => ((byte)0x1D, (byte)0x4E, (byte)0xD8),
            (_, true) => ((byte)0x9C, (byte)0xA3, (byte)0xAF),
            _ => ((byte)0x6B, (byte)0x72, (byte)0x80),
        };
        return KindBrushes[(k, dark)] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, bl));
    }

    /// <summary>"JPG image", "MP4 video", "Folder", "XYZ file"… in the app's language.</summary>
    static string TypeName(FileEntry f)
    {
        if (f.IsDir) return T("files.t.folder");
        var ext = Path.GetExtension(f.Name).TrimStart('.').ToUpperInvariant();
        string Fmt(string key) => T(key).Replace("{0}", ext);
        return KindOf(f) switch
        {
            FKind.Image => ext.Length > 0 ? Fmt("files.t.image") : T("files.t.file"),
            FKind.Video => Fmt("files.t.video"),
            FKind.Audio => Fmt("files.t.audio"),
            FKind.Doc => Fmt("files.t.doc"),
            FKind.App => T("files.t.app"),
            FKind.Archive => Fmt("files.t.zip"),
            _ => ext.Length > 0 ? Fmt("files.t.other") : T("files.t.file"),
        };
    }

    // =====================================================================  thumbnails

    static readonly SemaphoreSlim ThumbGate = new(2); // at most two phone pulls for pictures at once
    const long MaxThumbBytes = 25L * 1024 * 1024;

    /// <summary>The local copy of a picture, pulled into the cache (named by phone, path, size and date). Null when it can't be had or is no longer wanted.</summary>
    async Task<string?> GetThumbAsync(string serial, FileEntry f, Func<bool> wanted)
    {
        if (f.Size <= 0 || f.Size > MaxThumbBytes) return null;
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{serial}|{f.Full}|{f.Size}|{f.Date.Ticks}")));
        var file = Path.Combine(ThumbDir, key + Path.GetExtension(f.Name).ToLowerInvariant());
        if (File.Exists(file)) return file;
        await ThumbGate.WaitAsync();
        try
        {
            if (!wanted()) return null; // scrolled away while waiting
            if (File.Exists(file)) return file;
            Directory.CreateDirectory(ThumbDir);
            var part = file + ".part";
            var (code, _) = await RunAdbAsync(new[] { "pull", f.Full, part }, quiet: true, serial: serial);
            if (code != 0 || !File.Exists(part)) { try { File.Delete(part); } catch { } return null; }
            File.Move(part, file, true);
            return file;
        }
        catch { return null; }
        finally { ThumbGate.Release(); }
    }

    // =====================================================================  templates

    const string XamlHead = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";

    // Details view row: icon, name (+ folder in search results), date, type, size.
    const string RowXaml = "<DataTemplate " + XamlHead + @">
  <Grid Padding='12,0'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/>
    </Grid.ColumnDefinitions>
    <FontIcon x:Name='Icon' FontSize='20' Width='28' VerticalAlignment='Center'/>
    <StackPanel Grid.Column='1' VerticalAlignment='Center' Margin='10,6,8,6'>
      <TextBlock x:Name='FileName' TextTrimming='CharacterEllipsis' TextReadingOrder='DetectFromContent'/>
      <TextBlock x:Name='Where' Visibility='Collapsed' TextTrimming='CharacterEllipsis' TextWrapping='NoWrap' FlowDirection='LeftToRight' HorizontalAlignment='Left' Style='{StaticResource Secondary}'/>
    </StackPanel>
    <TextBlock x:Name='Date' Grid.Column='2' Width='140' Margin='8,0,0,0' VerticalAlignment='Center' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis' Style='{StaticResource Secondary}'/>
    <TextBlock x:Name='Kind' Grid.Column='3' Width='140' Margin='8,0,0,0' VerticalAlignment='Center' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis' Style='{StaticResource Secondary}'/>
    <TextBlock x:Name='Size' Grid.Column='4' Width='84' Margin='8,0,0,0' VerticalAlignment='Center' TextAlignment='End' TextWrapping='NoWrap' Style='{StaticResource Secondary}'/>
  </Grid>
</DataTemplate>";

    // Large icons tile: 120 px wide, picture (or coloured icon) above the name.
    const string TileXaml = "<DataTemplate " + XamlHead + @">
  <Grid Width='108' Padding='0,4,0,2' RowSpacing='4'>
    <Grid.RowDefinitions><RowDefinition Height='84'/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
    <FontIcon x:Name='Icon' FontSize='48' HorizontalAlignment='Center' VerticalAlignment='Center'/>
    <Image x:Name='Thumb' Width='104' Height='84' Stretch='UniformToFill' Visibility='Collapsed' HorizontalAlignment='Center'/>
    <TextBlock x:Name='FileName' Grid.Row='1' Height='34' TextAlignment='Center' TextWrapping='Wrap' MaxLines='2' TextTrimming='CharacterEllipsis' FontSize='12' TextReadingOrder='DetectFromContent'/>
  </Grid>
</DataTemplate>";

    static Style? RowStyle()
    {
        // Rows span the full width and carry no extra padding: the template does its own spacing.
        if (!Application.Current.Resources.TryGetValue("DefaultListViewItemStyle", out var basis) || basis is not Style bs) return null; // keep the stock rows
        var s = new Style(typeof(ListViewItem)) { BasedOn = bs };
        s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        s.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        s.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 40.0));
        return s;
    }

    // =====================================================================  the page's body

    sealed record NavTarget(string Glyph, string Label, string[] Match, Func<Task<string>> Resolve, string Root = "");

    sealed partial class FilesCtl
    {
        StackPanel navStack = null!;
        ListView placeList = null!, storageList = null!;
        readonly Dictionary<string, FontIcon> sortArrows = new();
        Button hdrDate = null!, hdrType = null!, hdrSize = null!;

        // details pane
        Border dPreview = null!;
        Image dImg = null!;
        FontIcon dIcon = null!;
        TextBlock dText = null!, dName = null!, dKind = null!;
        StackPanel dFacts = null!, dActions = null!;
        Button dOpen = null!, dPull = null!;
        CancellationTokenSource? detailsCts;

        static SolidColorBrush Clear => new(Colors.Transparent);
        bool Dark => w.Root.ActualTheme == ElementTheme.Dark;

        void BuildBody()
        {
            body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            navBox = BuildNav();
            listCard = BuildListCard();
            detailsBox = BuildDetails();
            Grid.SetColumn(listCard, 1);
            Grid.SetColumn(detailsBox, 2);
            body.Children.Add(navBox);
            body.Children.Add(listCard);
            body.Children.Add(detailsBox);
        }

        // ---- list

        Border BuildListCard()
        {
            header = BuildHeader();
            var rowStyle = RowStyle();
            list = new ListView
            {
                SelectionMode = ListViewSelectionMode.Extended,
                ItemTemplate = (DataTemplate)XamlReader.Load(RowXaml),
                Background = Clear,
            };
            if (rowStyle != null) list.ItemContainerStyle = rowStyle;
            tiles = new GridView
            {
                SelectionMode = ListViewSelectionMode.Extended,
                ItemTemplate = (DataTemplate)XamlReader.Load(TileXaml),
                Background = Clear,
                Padding = new Thickness(8),
                Visibility = Visibility.Collapsed,
            };
            AutomationProperties.SetName(list, T("files.title"));
            AutomationProperties.SetName(tiles, T("files.title"));
            list.ContainerContentChanging += (_, a) => Bind(a, tile: false);
            tiles.ContainerContentChanging += (_, a) => Bind(a, tile: true);
            list.SelectionChanged += (_, _) => OnSelectionChanged();
            tiles.SelectionChanged += (_, _) => OnSelectionChanged();
            list.DoubleTapped += async (_, e) => await OnDoubleTapped(e.OriginalSource);
            tiles.DoubleTapped += async (_, e) => await OnDoubleTapped(e.OriginalSource);

            ring = new ProgressRing { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            stateIcon = new FontIcon { FontSize = 44, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center };
            stateTitle = new TextBlock { Style = St("BodyStrongTextBlockStyle"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
            stateText = Tx("", "Secondary");
            stateText.TextAlignment = TextAlignment.Center;
            stateBtn = new Button { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
            stateBtn.Click += async (_, _) =>
            {
                if (stateBtn.Tag as string == "send") await SendPickedAsync();
                else await RefreshAsync();
            };
            stateBox = new StackPanel
            {
                Spacing = 8, MaxWidth = 380, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            stateBox.Children.Add(stateIcon);
            stateBox.Children.Add(stateTitle);
            stateBox.Children.Add(stateText);
            stateBox.Children.Add(stateBtn);

            // A grid with a brush so drops and right-clicks on empty space land here too.
            content = new Grid { Background = Clear };
            content.Children.Add(list);
            content.Children.Add(tiles);
            content.Children.Add(ring);
            content.Children.Add(stateBox);
            content.SizeChanged += (_, e) => ApplyColumns(e.NewSize.Width);
            content.ContextRequested += OnContextRequested;

            var inner = new Grid();
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(content, 1);
            inner.Children.Add(header);
            inner.Children.Add(content);
            return new Border { Style = St("Card"), Padding = new Thickness(0, 4, 0, 4), Child = inner };
        }

        async Task OnDoubleTapped(object source)
        {
            if (ItemUnder(source) is { } f) await OpenEntryAsync(f);
        }

        FileEntry? ItemUnder(object source)
        {
            var d = source as DependencyObject;
            while (d != null && d is not SelectorItem) d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d);
            return d is SelectorItem si && Cur.ItemFromContainer(si) is FileEntry f ? f : null;
        }

        // ---- column headers (details view)

        Grid BuildHeader()
        {
            Button Head(string col, string label, double width, bool right)
            {
                var arrow = new FontIcon { FontSize = 10, Visibility = Visibility.Collapsed, Glyph = "" };
                sortArrows[col] = arrow;
                var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                sp.Children.Add(new TextBlock { Text = label, Style = St("Secondary"), TextWrapping = TextWrapping.NoWrap });
                sp.Children.Add(arrow);
                var b = new Button
                {
                    Content = sp, Background = Clear, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(4),
                    Padding = right ? new Thickness(8, 4, 0, 4) : new Thickness(8, 4, 8, 4),
                    HorizontalContentAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                if (!double.IsNaN(width)) b.Width = width;
                AutomationProperties.SetName(b, T("files.sortby").Replace("{0}", label));
                b.Click += (_, _) => SetSort(col);
                return b;
            }
            var g = new Grid { Margin = new Thickness(12, 0, 12, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var _ in new[] { 0, 1, 2 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var name = Head("name", T("files.sort.name"), double.NaN, false);
            name.Padding = new Thickness(38, 4, 8, 4); // lines up with the file names (icon width + gap)
            hdrDate = Head("date", T("files.sort.date"), 148, false);
            hdrType = Head("type", T("files.sort.type"), 148, false);
            hdrSize = Head("size", T("files.sort.size"), 92, true);
            Grid.SetColumn(hdrDate, 1);
            Grid.SetColumn(hdrType, 2);
            Grid.SetColumn(hdrSize, 3);
            g.Children.Add(name);
            g.Children.Add(hdrDate);
            g.Children.Add(hdrType);
            g.Children.Add(hdrSize);
            return g;
        }

        void UpdateHeaderGlyphs()
        {
            foreach (var (col, arrow) in sortArrows)
            {
                bool on = col == w._filesSort;
                arrow.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                arrow.Glyph = w._filesSortDesc ? "" : "";
            }
        }

        void ApplyHeaderColumns()
        {
            hdrDate.Visibility = showDate ? Visibility.Visible : Visibility.Collapsed;
            hdrType.Visibility = showType ? Visibility.Visible : Visibility.Collapsed;
            hdrSize.Visibility = showSize ? Visibility.Visible : Visibility.Collapsed;
        }

        void ApplyRowColumns(FrameworkElement root)
        {
            ((FrameworkElement)root.FindName("Date")).Visibility = showDate ? Visibility.Visible : Visibility.Collapsed;
            ((FrameworkElement)root.FindName("Kind")).Visibility = showType ? Visibility.Visible : Visibility.Collapsed;
            ((FrameworkElement)root.FindName("Size")).Visibility = showSize ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- rows and tiles

        bool IsCut(FileEntry f) => w._clipOp == "cut" && w._clipSerial == serial && w._clipPaths.Contains(f.Full);

        void RefreshOpacity()
        {
            foreach (var lv in new ListViewBase[] { list, tiles })
                if (lv.ItemsPanelRoot != null)
                    foreach (var c in lv.ItemsPanelRoot.Children)
                        if (c is SelectorItem { Content: FileEntry f, ContentTemplateRoot: FrameworkElement r }) r.Opacity = IsCut(f) ? 0.5 : 1;
        }

        void Bind(ContainerContentChangingEventArgs a, bool tile)
        {
            if (a.InRecycleQueue || a.Item is not FileEntry f || a.ItemContainer.ContentTemplateRoot is not FrameworkElement root) return;
            var kind = KindOf(f);
            var icon = (FontIcon)root.FindName("Icon");
            icon.Glyph = KindGlyph(kind);
            icon.Foreground = KindBrush(kind, Dark);
            ((TextBlock)root.FindName("FileName")).Text = f.Name;
            root.Opacity = IsCut(f) ? 0.5 : 1;
            var type = TypeName(f);
            AutomationProperties.SetName(a.ItemContainer,
                string.Join(", ", new[] { f.Name, type, f.IsDir ? "" : FormatSize(f.Size), FormatDate(f.Date) }.Where(s => s.Length > 0)));
            if (!tile)
            {
                ((TextBlock)root.FindName("Date")).Text = FormatDate(f.Date);
                ((TextBlock)root.FindName("Kind")).Text = type;
                ((TextBlock)root.FindName("Size")).Text = f.IsDir ? "" : FormatSize(f.Size);
                var where = (TextBlock)root.FindName("Where");
                where.Text = found != null ? f.Dir : "";
                where.Visibility = found != null ? Visibility.Visible : Visibility.Collapsed;
                ApplyRowColumns(root);
                return;
            }
            var thumb = (Image)root.FindName("Thumb");
            thumb.Source = null;
            thumb.Visibility = Visibility.Collapsed;
            icon.Visibility = Visibility.Visible;
            a.ItemContainer.Tag = f; // which file this recycled tile shows now
            if (kind == FKind.Image) _ = LoadTileThumbAsync(a.ItemContainer, f, thumb, icon);
        }

        async Task LoadTileThumbAsync(SelectorItem container, FileEntry f, Image img, FontIcon icon)
        {
            bool Wanted() => IsLive && Icons && ReferenceEquals(container.Tag, f);
            var file = await w.GetThumbAsync(serial, f, Wanted);            if (file == null || !Wanted()) return;
            ShowImage(img, file, 240, () => { img.Visibility = Visibility.Collapsed; icon.Visibility = Visibility.Visible; });
            img.Visibility = Visibility.Visible;
            icon.Visibility = Visibility.Collapsed;
        }

        static void ShowImage(Image img, string file, int decodeWidth, Action failed)
        {
            var bmp = new BitmapImage { DecodePixelWidth = decodeWidth };
            bmp.ImageFailed += (_, _) => failed();
            bmp.UriSource = new Uri(file);
            img.Source = bmp;
        }
    }
}
