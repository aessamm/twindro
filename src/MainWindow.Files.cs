using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using static Twindro.L;

namespace Twindro;

// "Phone files": browse the phone's storage, copy files to the computer, send files to the phone, delete.
public sealed partial class MainWindow
{
    sealed record FileEntry(string Name, string Full, bool IsDir, long Size, DateTime Date);

    const string PhoneRoot = "/sdcard";

    // Kept for the app run, so coming back to the page shows the folder the user left.
    string _filesPath = PhoneRoot;

    // Non-null while a copy / send / delete / open job runs; it is the text shown next to the busy ring.
    // A field (not page state) so that two transfers can never overlap, even if the page is rebuilt meanwhile.
    string? _filesBusyText;

    // Bumped each time the page is built, so a job that finishes after the user left the page does not touch stale controls.
    int _filesGen;

    // =====================================================================  parsing

    // toybox `ls -la`:  drwxrws--- 2 u0_a253 media_rw 3452 2025-12-11 14:48 Alarms
    // Everything after the single space that follows the time is the name (it may contain spaces).
    static readonly Regex LsLine = new(
        @"^([-dlcbps])\S*\s+\d+\s+\S+\s+\S+\s+(?:\d+,\s*)?(\d+)\s+(\d{4}-\d{2}-\d{2})\s+(\d{2}:\d{2}) (.+)$",
        RegexOptions.Compiled);

    static List<FileEntry> ParseListing(string output, string dir)
    {
        var list = new List<FileEntry>();
        var prefix = dir.TrimEnd('/') + "/";
        foreach (var raw in output.Split('\n'))
        {
            var m = LsLine.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue; // "total N", error lines
            var name = m.Groups[5].Value;
            char kind = m.Groups[1].Value[0];
            if (kind == 'l')
            {
                var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
                if (arrow > 0) name = name[..arrow];
            }
            if (name == "." || name == "..") continue;
            long.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size);
            DateTime.TryParseExact(m.Groups[3].Value + " " + m.Groups[4].Value, "yyyy-MM-dd HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            // A symlink is shown as a folder: the links people meet (/sdcard itself, storage shortcuts) all lead to folders.
            list.Add(new FileEntry(name, prefix + name, kind is 'd' or 'l', size, date));
        }
        return list.OrderBy(e => !e.IsDir).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Quotes text for the phone's shell: inside single quotes only ' needs care.</summary>
    static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    static List<(string Label, string Path)> Crumbs(string path)
    {
        var list = new List<(string, string)>();
        string acc, rest;
        if (path == PhoneRoot || path.StartsWith(PhoneRoot + "/", StringComparison.Ordinal))
        {
            list.Add((T("files.root"), PhoneRoot));
            acc = PhoneRoot;
            rest = path[PhoneRoot.Length..];
        }
        else { list.Add(("/", "/")); acc = ""; rest = path; }
        foreach (var seg in rest.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += "/" + seg;
            list.Add((seg, acc));
        }
        return list;
    }

    static string? ParentOf(string path)
    {
        if (path == PhoneRoot || path == "/") return null; // /sdcard is the top of what the page shows
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? bytes + " B" : v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[i];
    }

    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".heic", ".heif" };
    static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".3gp", ".m4v" };
    static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".aac", ".wav", ".ogg", ".opus", ".flac", ".amr" };
    static readonly HashSet<string> ApkExt = new(StringComparer.OrdinalIgnoreCase) { ".apk", ".apks", ".xapk" };
    static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".txt", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".rtf", ".csv", ".md" };

    // Files that Windows would run. A file taken from a phone must never start by itself.
    static readonly HashSet<string> ProgramExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse",
        ".wsf", ".wsh", ".hta", ".lnk", ".url", ".cpl", ".jar", ".reg", ".pif", ".appx", ".msix", ".application", ".dll",
    };

    static string FileGlyph(FileEntry f)
    {
        if (f.IsDir) return "";
        var ext = System.IO.Path.GetExtension(f.Name);
        if (ImageExt.Contains(ext)) return "";
        if (VideoExt.Contains(ext)) return "";
        if (AudioExt.Contains(ext)) return "";
        if (ApkExt.Contains(ext)) return "";
        if (DocExt.Contains(ext)) return "";
        return "";
    }

    static string SafeFileName(string name)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length == 0 ? "file" : name;
    }

    // Deleting is only offered inside the phone's storage, never for a top-level entry such as /sdcard itself.
    static bool IsDeletable(FileEntry f) => f.Full.StartsWith(PhoneRoot + "/", StringComparison.Ordinal);

    // =====================================================================  page

    // One row: type icon, name, size, date. Filled in ContainerContentChanging.
    const string FileRowXaml = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Grid ColumnSpacing='12' Padding='0,6'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='Auto'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/>
    </Grid.ColumnDefinitions>
    <FontIcon x:Name='Icon' FontSize='18' VerticalAlignment='Center'/>
    <TextBlock x:Name='FileName' Grid.Column='1' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
    <TextBlock x:Name='Size' Grid.Column='2' Width='80' VerticalAlignment='Center' TextAlignment='End' Style='{StaticResource Secondary}'/>
    <TextBlock x:Name='Date' Grid.Column='3' Width='116' VerticalAlignment='Center' Style='{StaticResource Secondary}'/>
  </Grid>
</DataTemplate>";

    UIElement FilesPage()
    {
        var p = PagePanel(T("files.title"), T("files.sub"));
        if (SelectedDevice?.Status != "device")
        {
            // Same empty state as the other pages: what is missing + one action.
            var howto = new Button { Content = T("dev.howto") };
            howto.Click += (_, _) => Go("setup");
            p.Children.Add(Card("", T("files.none"), T("files.none.d"), howto));
            return p;
        }

        int gen = ++_filesGen;
        string current = _filesPath;
        List<FileEntry> entries = new();
        bool loading = false, failed = false, picking = false, narrow = false;
        int loadId = 0;
        List<(string Label, string Path)> crumbs = new();

        bool Alive() => gen == _filesGen && _page == "files";

        // ---- path bar
        var bar = new BreadcrumbBar { FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(bar, T("files.bar"));
        var up = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 } };
        foreach (var (b, label) in new[] { (up, T("files.up")), (refresh, T("files.refresh")) })
        {
            AutomationProperties.SetName(b, label);
            ToolTipService.SetToolTip(b, label);
        }
        var pathRow = new Grid { ColumnSpacing = 8 };
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pathRow.Children.Add(bar);
        Grid.SetColumn(up, 1);
        Grid.SetColumn(refresh, 2);
        pathRow.Children.Add(up);
        pathRow.Children.Add(refresh);

        // ---- quick places
        var places = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        var placeTargets = new List<(Button Button, Func<Task<string>> Target)>(); // wired once LoadAsync exists
        void AddPlace(string glyph, string label, Func<Task<string>> target)
        {
            var b = IconButton(glyph, label);
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            places.Children.Add(b);
            placeTargets.Add((b, target));
        }
        AddPlace("", T("files.root"), () => Task.FromResult(PhoneRoot));
        AddPlace("", T("files.camera"), () => Task.FromResult("/sdcard/DCIM/Camera"));
        AddPlace("", T("files.screens"), ResolveScreenshotsAsync);
        AddPlace("", T("files.downloads"), () => Task.FromResult("/sdcard/Download"));
        AddPlace("", T("files.docs"), () => Task.FromResult("/sdcard/Documents"));
        AddPlace("", T("files.whatsapp"), () => Task.FromResult("/sdcard/Android/media/com.whatsapp/WhatsApp/Media"));
        MakeResponsiveGrid(places, w => w >= 480 ? 3 : 2);

        // ---- command bar
        var copyBtn = IconButton("", T("files.copy"));
        var sendBtn = IconButton("", T("files.send"));
        var delBtn = IconButton("", T("files.delete"));
        var commands = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        foreach (var b in new[] { copyBtn, sendBtn, delBtn })
        {
            b.HorizontalAlignment = HorizontalAlignment.Stretch;
            b.HorizontalContentAlignment = HorizontalAlignment.Center;
            commands.Children.Add(b);
        }
        MakeResponsiveGrid(commands, w => w >= 480 ? 3 : 1);
        var count = Tx("", "Secondary");
        count.HorizontalAlignment = HorizontalAlignment.Right; // mirrored in RTL: always the end of the line
        var commandBody = new StackPanel { Spacing = 8 };
        commandBody.Children.Add(commands);
        commandBody.Children.Add(count);

        // ---- states
        var working = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        working.Children.Add(new ProgressRing { IsActive = true, Width = 24, Height = 24 });
        var workText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        working.Children.Add(workText);
        var msg = Tx("", "Secondary");
        msg.Margin = new Thickness(2, 12, 0, 0);

        // ---- list
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Extended,
            ItemTemplate = (DataTemplate)XamlReader.Load(FileRowXaml),
        };
        AutomationProperties.SetName(list, T("files.title"));
        var listCard = new Border { Style = St("Card"), Child = list, Padding = new Thickness(8, 4, 8, 4) };

        // The page is inside a ScrollViewer, so the list needs a height limit or it would not virtualise.
        void FitList(object? s, SizeChangedEventArgs? e) => list.MaxHeight = Math.Max(240, _host.ActualHeight - 440);
        list.Loaded += (_, _) => { _host.SizeChanged += FitList; FitList(null, null); };
        list.Unloaded += (_, _) => _host.SizeChanged -= FitList;

        void ApplyNarrow(FrameworkElement root)
        {
            var v = narrow ? Visibility.Collapsed : Visibility.Visible;
            ((FrameworkElement)root.FindName("Size")).Visibility = v;
            ((FrameworkElement)root.FindName("Date")).Visibility = v;
        }

        // Too narrow for four columns: drop size and date, keep icon and name.
        list.SizeChanged += (_, e) =>
        {
            bool n = e.NewSize.Width < 560;
            if (n == narrow) return;
            narrow = n;
            if (list.ItemsPanelRoot == null) return;
            foreach (var c in list.ItemsPanelRoot.Children)
                if (c is ListViewItem { ContentTemplateRoot: FrameworkElement r }) ApplyNarrow(r);
        };

        list.ContainerContentChanging += (_, a) =>
        {
            if (a.InRecycleQueue || a.Item is not FileEntry f) return;
            var root = (FrameworkElement)a.ItemContainer.ContentTemplateRoot;
            ((FontIcon)root.FindName("Icon")).Glyph = FileGlyph(f);
            ((TextBlock)root.FindName("FileName")).Text = f.Name;
            ((TextBlock)root.FindName("Size")).Text = f.IsDir ? "" : FormatSize(f.Size);
            ((TextBlock)root.FindName("Date")).Text = f.Date == default ? "" : f.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            AutomationProperties.SetName(a.ItemContainer, f.Name); // otherwise screen readers hear the record's ToString()
            ApplyNarrow(root);
        };

        List<FileEntry> Selected() => list.SelectedItems.OfType<FileEntry>().ToList();

        // ---- rendering
        void UpdateCommands()
        {
            var sel = Selected();
            bool idle = _filesBusyText == null && !picking;
            copyBtn.IsEnabled = idle && sel.Count > 0;
            sendBtn.IsEnabled = idle && !loading && !failed;
            delBtn.IsEnabled = idle && sel.Count > 0 && sel.All(IsDeletable);
            count.Text = sel.Count > 0 ? T("files.selected").Replace("{0}", sel.Count.ToString()) : "";
            count.Visibility = sel.Count > 0 ? Visibility.Visible : Visibility.Collapsed; // no empty line under the buttons
        }

        void Render()
        {
            crumbs = Crumbs(current);
            bar.ItemsSource = crumbs.Select(c => c.Label).ToList();
            up.IsEnabled = ParentOf(current) != null;

            working.Visibility = loading || _filesBusyText != null ? Visibility.Visible : Visibility.Collapsed;
            workText.Text = _filesBusyText ?? T("files.loading");
            bool showList = !loading && !failed && entries.Count > 0;
            listCard.Visibility = showList ? Visibility.Visible : Visibility.Collapsed;
            msg.Text = failed ? T("files.fail") : T("files.empty");
            msg.Visibility = !loading && !showList ? Visibility.Visible : Visibility.Collapsed;
            UpdateCommands();
        }

        // ---- loading
        async Task LoadAsync(string path)
        {
            int my = ++loadId;
            current = _filesPath = path;
            loading = true;
            failed = false;
            Render();
            // The remote shell parses this string, so the folder is single-quoted inside it.
            var (code, output) = await RunAdbAsync(new[] { "shell", "ls -la " + ShQuote(path.TrimEnd('/') + "/") });
            if (my != loadId || gen != _filesGen) return; // the user moved on to another folder or page
            loading = false;
            if (code != 0)
            {
                failed = true;
                entries = new();
                list.ItemsSource = null;
                Render();
                if (Alive())
                    ShowInfo(InfoBarSeverity.Error, T("files.fail"), T("files.fail.d"), T("msg.showlog"), () => Go("log"));
                return;
            }
            entries = ParseListing(output, path);
            list.ItemsSource = entries;
            Render();
        }

        async Task<string> ResolveScreenshotsAsync()
        {
            // Phones keep screenshots in one of two places, depending on the maker.
            const string first = "/sdcard/DCIM/Screenshots", second = "/sdcard/Pictures/Screenshots";
            var (code, _) = await RunAdbAsync(new[] { "shell", "[ -d " + ShQuote(first) + " ]" });
            return code == 0 ? first : second;
        }

        // ---- jobs
        /// <summary>Runs one transfer at a time: shows the busy text, disables the command buttons, always clears the state.</summary>
        async Task RunBusy(string text, Func<Task> job)
        {
            if (_filesBusyText != null) return;
            _filesBusyText = text;
            Render();
            try { await job(); }
            catch (Exception ex)
            {
                Log("[error] " + ex.Message);
                ShowInfo(InfoBarSeverity.Error, T("files.fail"), ex.Message);
            }
            finally
            {
                _filesBusyText = null;
                if (gen == _filesGen) Render();
            }
        }

        string N(int n) => n.ToString();

        void ShowAdbError(string title, string output) =>
            ShowInfo(InfoBarSeverity.Error, title, LastLine(output) is { Length: > 0 } last ? last : T("tools.unknown"), T("msg.showlog"), () => Go("log"));

        async Task SendAsync(List<string> paths)
        {
            if (paths.Count == 0 || _filesBusyText != null || loading || failed) return;
            var target = current;
            await RunBusy(T("files.sending").Replace("{0}", N(paths.Count)), async () =>
            {
                foreach (var path in paths)
                {
                    var (code, output) = await RunAdbAsync(new[] { "push", path, target.TrimEnd('/') + "/" });
                    if (code != 0)
                    {
                        ShowAdbError(T("tools.send.fail").Replace("{0}", System.IO.Path.GetFileName(path.TrimEnd('\\', '/'))), output);
                        return;
                    }
                }
                ShowInfo(InfoBarSeverity.Success, T("tools.sent"), T("files.sent.d").Replace("{0}", N(paths.Count)));
            });
            if (Alive() && current == target) await LoadAsync(current);
        }

        async Task SendPickedAsync()
        {
            if (picking || _filesBusyText != null) return;
            picking = true;
            UpdateCommands();
            IReadOnlyList<Windows.Storage.StorageFile>? files;
            try { files = await NewOpenPicker("*").PickMultipleFilesAsync(); }
            finally { picking = false; UpdateCommands(); }
            if (files == null || files.Count == 0) return;
            await SendAsync(files.Select(f => f.Path).ToList());
        }

        async Task CopyAsync()
        {
            var sel = Selected();
            if (sel.Count == 0 || picking || _filesBusyText != null) return;
            picking = true;
            UpdateCommands();
            Windows.Storage.StorageFolder? folder;
            try
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
                picker.FileTypeFilter.Add("*");
                folder = await picker.PickSingleFolderAsync();
            }
            finally { picking = false; UpdateCommands(); }
            if (folder == null) return;
            var dest = folder.Path;
            await RunBusy(T("files.copying").Replace("{0}", N(sel.Count)), async () =>
            {
                foreach (var item in sel)
                {
                    // Pulling a folder copies everything inside it.
                    var (code, output) = await RunAdbAsync(new[] { "pull", item.Full, dest });
                    if (code != 0)
                    {
                        ShowAdbError(T("files.copy.fail").Replace("{0}", item.Name), output);
                        return;
                    }
                }
                ShowInfo(InfoBarSeverity.Success, T("files.copied").Replace("{0}", N(sel.Count)), dest, T("msg.openfolder"), () => OpenFolder(dest));
            });
        }

        async Task DeleteAsync()
        {
            var sel = Selected();
            if (sel.Count == 0 || picking || _filesBusyText != null || !sel.All(IsDeletable)) return;

            var body = new StackPanel { Spacing = 12 };
            var names = string.Join("\n", sel.Take(5).Select(f => f.Name));
            if (sel.Count > 5) names += "\n" + T("files.del.more").Replace("{0}", N(sel.Count - 5));
            body.Children.Add(new TextBlock { Text = names, TextWrapping = TextWrapping.Wrap, Style = St("BodyStrongTextBlockStyle") });
            body.Children.Add(new TextBlock { Text = T("files.del.warn"), TextWrapping = TextWrapping.Wrap });
            var dlg = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                FlowDirection = Root.FlowDirection,
                Title = T("files.del.title"),
                Content = body,
                PrimaryButtonText = T("files.delete"),
                CloseButtonText = T("cancel"),
                DefaultButton = ContentDialogButton.Close, // Enter must not delete
            };
            picking = true; // only one dialog at a time
            UpdateCommands();
            ContentDialogResult result;
            try { result = await dlg.ShowAsync(); }
            finally { picking = false; UpdateCommands(); }
            if (result != ContentDialogResult.Primary) return;

            var target = current;
            await RunBusy(T("files.deleting").Replace("{0}", N(sel.Count)), async () =>
            {
                foreach (var item in sel)
                {
                    var (code, output) = await RunAdbAsync(new[] { "shell", "rm -rf " + ShQuote(item.Full) });
                    if (code != 0)
                    {
                        ShowAdbError(T("files.del.fail").Replace("{0}", item.Name), output);
                        return;
                    }
                }
                ShowInfo(InfoBarSeverity.Success, T("files.deleted").Replace("{0}", N(sel.Count)), "");
            });
            if (Alive() && current == target) await LoadAsync(current);
        }

        async Task OpenFileAsync(FileEntry f)
        {
            await RunBusy(T("files.opening").Replace("{0}", f.Name), async () =>
            {
                var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Twindro");
                Directory.CreateDirectory(dir);
                var local = System.IO.Path.Combine(dir, SafeFileName(f.Name));
                var (code, output) = await RunAdbAsync(new[] { "pull", f.Full, local });
                if (code != 0)
                {
                    ShowAdbError(T("files.open.fail").Replace("{0}", f.Name), output);
                    return;
                }
                if (ProgramExt.Contains(System.IO.Path.GetExtension(local)))
                {
                    ShowInfo(InfoBarSeverity.Warning, T("files.exe"), T("files.exe.d"));
                    Process.Start("explorer.exe", $"/select,\"{local}\"");
                    return;
                }
                Process.Start(new ProcessStartInfo(local) { UseShellExecute = true });
            });
        }

        async Task OpenEntryAsync(FileEntry f)
        {
            if (f.IsDir) await LoadAsync(f.Full);
            else await OpenFileAsync(f);
        }

        // ---- wiring
        foreach (var (button, target) in placeTargets)
            button.Click += async (_, _) => await LoadAsync(await target());
        bar.ItemClicked += async (_, e) =>
        {
            if (e.Index >= 0 && e.Index < crumbs.Count) await LoadAsync(crumbs[e.Index].Path);
        };
        up.Click += async (_, _) => { if (ParentOf(current) is { } parent) await LoadAsync(parent); };
        refresh.Click += async (_, _) => await LoadAsync(current);
        copyBtn.Click += async (_, _) => await CopyAsync();
        sendBtn.Click += async (_, _) => await SendPickedAsync();
        delBtn.Click += async (_, _) => await DeleteAsync();
        list.SelectionChanged += (_, _) => UpdateCommands();
        list.DoubleTapped += async (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement { DataContext: FileEntry f }) await OpenEntryAsync(f);
        };
        list.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter && e.OriginalSource is ListViewItem && list.SelectedItems.Count == 1 && list.SelectedItem is FileEntry f)
            {
                e.Handled = true;
                await OpenEntryAsync(f);
            }
        };

        // Files dropped from Explorer anywhere on the page go into the folder on show.
        p.AllowDrop = true;
        p.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent); // a panel only receives a drop where it has a brush
        p.DragOver += (_, e) =>
        {
            if (sendBtn.IsEnabled && e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = T("files.send");
            }
        };
        p.Drop += async (_, e) =>
        {
            if (!sendBtn.IsEnabled || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            var deferral = e.GetDeferral();
            List<string> paths;
            try { paths = (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(s => !string.IsNullOrEmpty(s)).ToList(); }
            finally { deferral.Complete(); }
            await SendAsync(paths);
        };

        p.Children.Add(new Border { Style = St("Card"), Child = pathRow });
        p.Children.Add(Section(T("files.places")));
        p.Children.Add(new Border { Style = St("Card"), Child = places });
        p.Children.Add(new Border { Style = St("Card"), Child = commandBody, Margin = new Thickness(0, 8, 0, 0) });
        p.Children.Add(working);
        p.Children.Add(msg);
        p.Children.Add(listCard);
        Render();
        _ = LoadAsync(current);
        return p;
    }
}
