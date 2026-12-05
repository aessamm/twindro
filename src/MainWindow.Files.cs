using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using static Twindro.L;

namespace Twindro;

// "Phone files": a file manager for the phone's storage. This file: shared data, parsing and the page itself
// (layout, loading, searching, selection, keys). MainWindow.FilesOps.cs: everything that changes files.
// MainWindow.FilesView.cs: rows, tiles, icons, thumbnails, menus, the places pane and the details pane.
public sealed partial class MainWindow
{
    sealed record FileEntry(string Name, string Full, bool IsDir, long Size, DateTime Date)
    {
        /// <summary>The folder this entry is in.</summary>
        public string Dir { get { var i = Full.LastIndexOf('/'); return i <= 0 ? "/" : Full[..i]; } }
    }

    /// <summary>An SD card or USB drive: Path is /storage/&lt;id&gt;.</summary>
    sealed record Volume(string Path, string Label);

    sealed record Space(long Free, long Total);

    const string PhoneRoot = "/sdcard";
    const string ClipFormat = "Twindro.PhoneFiles";

    // Kept for the app run, so coming back to the page shows the folder the user left.
    string _filesPath = PhoneRoot;

    // Bumped each time the page is built, so a job that finishes after the user left the page does not touch stale controls.
    int _filesGen;

    // SD cards and free space, read when the page opens and on Refresh.
    List<Volume> _filesVolumes = new();
    readonly Dictionary<string, Space> _filesSpace = new();

    // Remembered in state.json.
    string _filesSort = "name";
    bool _filesSortDesc;
    string _filesView = "details";
    bool? _filesPane;   // null = automatic: shown when the window is wide enough
    bool _filesHidden;

    // What this app last put on the clipboard (to fade cut items). The clipboard itself is the truth.
    string _clipSerial = "";
    string _clipOp = "";
    HashSet<string> _clipPaths = new();

    // =====================================================================  parsing

    // toybox `ls -la`:  drwxrws--- 2 u0_a253 media_rw 3452 2025-12-11 14:48 Alarms
    // Everything after the single space that follows the time is the name (it may contain spaces).
    static readonly Regex LsLine = new(
        @"^([-dlcbps])\S*\s+\d+\s+\S+\s+\S+\s+(?:\d+,\s*)?(\d+)\s+(\d{4}-\d{2}-\d{2})\s+(\d{2}:\d{2}) (.+)$",
        RegexOptions.Compiled);

    /// <summary>Parses `ls -la` output. fullPaths: the names are whole paths (output of find ... ls -lad).</summary>
    static List<FileEntry> ParseListing(string output, string dir, bool fullPaths = false)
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
            string full, leaf;
            if (fullPaths)
            {
                full = name;
                while (full.Contains("//", StringComparison.Ordinal)) full = full.Replace("//", "/");
                leaf = full[(full.LastIndexOf('/') + 1)..];
            }
            else
            {
                if (name == "." || name == "..") continue;
                leaf = name;
                full = prefix + name;
            }
            if (leaf.Length == 0) continue;
            long.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var size);
            DateTime.TryParseExact(m.Groups[3].Value + " " + m.Groups[4].Value, "yyyy-MM-dd HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var date);
            // A symlink is shown as a folder: the links people meet (/sdcard itself, storage shortcuts) all lead to folders.
            list.Add(new FileEntry(leaf, full, kind is 'd' or 'l', size, date));
        }
        return list;
    }

    /// <summary>Quotes text for the phone's shell: inside single quotes only ' needs care.</summary>
    static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int StrCmpLogicalW(string a, string b);

    /// <summary>Names the way Explorer orders them: IMG_2 before IMG_10, no regard to case.</summary>
    static int NameCompare(string a, string b) => StrCmpLogicalW(a, b);

    /// <summary>Folders first, then by the chosen column. The name breaks ties.</summary>
    List<FileEntry> SortEntries(IEnumerable<FileEntry> src)
    {
        var list = src.ToList();
        int dir = _filesSortDesc ? -1 : 1;
        list.Sort((a, b) =>
        {
            if (a.IsDir != b.IsDir) return a.IsDir ? -1 : 1;
            int c = _filesSort switch
            {
                "date" => a.Date.CompareTo(b.Date),
                "size" => a.IsDir ? 0 : a.Size.CompareTo(b.Size),
                "type" => string.Compare(TypeName(a), TypeName(b), StringComparison.CurrentCultureIgnoreCase),
                _ => NameCompare(a.Name, b.Name),
            } * dir;
            return c != 0 ? c : NameCompare(a.Name, b.Name);
        });
        return list;
    }

    static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? bytes + " B" : v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture) + " " + units[i];
    }

    static string FormatDate(DateTime d) => d == default ? "" : d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    static string Leaf(string path) => path[(path.TrimEnd('/').LastIndexOf('/') + 1)..].TrimEnd('/');

    static string DirOf(string path)
    {
        var i = path.TrimEnd('/').LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    /// <summary>True when the path is a folder or file inside the phone's storage (not the storage root itself).</summary>
    static bool IsInsideStorage(string p) =>
        p.StartsWith(PhoneRoot + "/", StringComparison.Ordinal) || Regex.IsMatch(p, @"^/storage/[^/]+/.+");

    /// <summary>The storage root a path belongs to: /sdcard, an SD card path, or "".</summary>
    string RootOf(string path)
    {
        foreach (var v in _filesVolumes)
            if (path == v.Path || path.StartsWith(v.Path + "/", StringComparison.Ordinal)) return v.Path;
        if (path == PhoneRoot || path.StartsWith(PhoneRoot + "/", StringComparison.Ordinal)) return PhoneRoot;
        return "";
    }

    List<(string Label, string Path)> Crumbs(string path)
    {
        var list = new List<(string, string)>();
        string acc, rest;
        var root = RootOf(path);
        if (root.Length > 0)
        {
            var label = root == PhoneRoot ? T("files.root") : _filesVolumes.First(v => v.Path == root).Label;
            list.Add((label, root));
            acc = root;
            rest = path[root.Length..];
        }
        else { list.Add(("/", "/")); acc = ""; rest = path; }
        foreach (var seg in rest.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += "/" + seg;
            list.Add((seg, acc));
        }
        return list;
    }

    string? ParentOf(string path)
    {
        if (path == PhoneRoot || path == "/" || _filesVolumes.Any(v => v.Path == path)) return null; // top of what the page shows
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    // =====================================================================  page

    UIElement FilesPage()
    {
        if (SelectedDevice?.Status != "device")
        {
            // Same empty state as the other pages: what is missing + one action.
            var p = PagePanel(T("files.title"), null);
            var howto = new Button { Content = T("dev.howto") };
            howto.Click += (_, _) => Go("setup");
            p.Children.Add(Card("", T("files.none"), T("files.none.d"), howto));
            return p;
        }
        return new FilesCtl(this, SelectedDevice.Serial, ++_filesGen).Build();
    }

    /// <summary>One built page: its controls and the state of the folder being shown. Dropped when the user leaves the page.</summary>
    sealed partial class FilesCtl
    {
        readonly MainWindow w;
        readonly string serial;
        readonly int gen;

        // ---- what is shown
        string current;
        List<FileEntry> folder = new();     // the folder's own entries
        List<FileEntry>? found;             // results of a search in all sub-folders; null = showing the folder
        string foundFor = "";
        string query = "";                  // text in the search box
        List<FileEntry> shown = new();      // after hidden-file filter, text filter and sorting
        bool loading, failed, ringOn, searching, suppressSel, dialogOpen, ready;
        string failReason = "";
        int loadId, searchId;
        CancellationTokenSource? loadCts, searchCts;
        readonly List<string> back = new(), fwd = new();
        List<(string Label, string Path)> crumbs = new();

        // ---- controls
        Grid page = null!, body = null!, content = null!;
        CommandBar cmd = null!;
        AppBarButton btnNew = null!, btnCut = null!, btnCopy = null!, btnPaste = null!, btnRename = null!, btnDelete = null!, btnPull = null!, btnSend = null!, btnSort = null!, btnView = null!;
        AppBarToggleButton btnSelect = null!, btnPane = null!, btnHidden = null!;
        Button btnBack = null!, btnFwd = null!, btnUp = null!, btnRefresh = null!;
        DropDownButton btnPlaces = null!;
        BreadcrumbBar bar = null!;
        AutoSuggestBox search = null!;
        Border navBox = null!, detailsBox = null!, listCard = null!;
        ListView list = null!;
        GridView tiles = null!;
        Grid header = null!;
        ProgressRing ring = null!;
        StackPanel stateBox = null!;
        FontIcon stateIcon = null!;
        TextBlock stateTitle = null!, stateText = null!;
        Button stateBtn = null!;
        bool showDate = true, showType = true, showSize = true;

        bool IsLive => gen == w._filesGen && w._page == "files";
        bool Icons => w._filesView == "icons";
        ListViewBase Cur => Icons ? tiles : list;
        // Win32 key state: InputKeyboardSource.GetKeyStateForCurrentThread does not report modifiers reliably in WinUI 3 desktop apps.
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);
        static bool IsCtrl => GetKeyState(0x11) < 0;
        static bool IsShift => GetKeyState(0x10) < 0;
        static bool IsAlt => GetKeyState(0x12) < 0;

        public FilesCtl(MainWindow w, string serial, int gen)
        {
            this.w = w;
            this.serial = serial;
            this.gen = gen;
            current = w._filesPath;
        }

        List<FileEntry> Selected() => Cur.SelectedItems.OfType<FileEntry>().ToList();

        HashSet<string> SelectedPaths() => Selected().Select(f => f.Full).ToHashSet();

        // =====================================================================  build

        public UIElement Build()
        {
            page = new Grid { Tag = "fill", Padding = new Thickness(24, 16, 24, 8), RowSpacing = 8 };
            for (int i = 0; i < 6; i++)
                page.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            void Place(UIElement e, int row) { Grid.SetRow((FrameworkElement)e, row); page.Children.Add(e); }

            Place(Tx(T("files.title"), "TitleTextBlockStyle"), 0);
            BuildCommandBar();
            Place(cmd, 1);
            Place(BuildAddressRow(), 2);
            BuildBody();
            Place(body, 3);
            Place(BuildStrip(), 4);
            Place(BuildStatus(), 5);

            WireKeys();
            WireDrop();
            page.SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
            w.FilesJobChanged += OnJobChanged;
            try { Clipboard.ContentChanged += OnClipboardChanged; } catch { /* Paste is then only refreshed when the page gets focus */ }
            page.Unloaded += (_, _) =>
            {
                w.FilesJobChanged -= OnJobChanged;
                try { Clipboard.ContentChanged -= OnClipboardChanged; } catch { }
                loadCts?.Cancel();
                searchCts?.Cancel();
                detailsCts?.Cancel();
            };
            page.GotFocus += (_, _) => UpdateCommands(); // the clipboard may have changed in another program

            ApplyViewVisibility();
            ApplyWidth(page.ActualWidth > 0 ? page.ActualWidth : 1000);
            UpdateChrome();
            UpdateCommands();
            OnJobChanged();
            _ = w.TrimFilesCachesAsync();
            _ = RefreshStorageAsync();
            _ = LoadAsync(current, record: false);
            return page;
        }

        void OnClipboardChanged(object? s, object e)
        {
            // Another program copied something: ours is no longer waiting to be moved.
            page.DispatcherQueue.TryEnqueue(() =>
            {
                if (!IsLive) return;
                try
                {
                    if (!Clipboard.GetContent().Contains(ClipFormat)) { w._clipPaths = new(); w._clipOp = ""; RefreshOpacity(); }
                }
                catch { }
                UpdateCommands();
            });
        }

        // =====================================================================  layout

        void ApplyWidth(double width)
        {
            bool navShow = width >= 760;
            navBox.Visibility = navShow ? Visibility.Visible : Visibility.Collapsed;
            btnPlaces.Visibility = navShow ? Visibility.Collapsed : Visibility.Visible;
            bool pane = PaneVisible(width);
            if (detailsBox.Visibility != (pane ? Visibility.Visible : Visibility.Collapsed))
            {
                detailsBox.Visibility = pane ? Visibility.Visible : Visibility.Collapsed;
                if (pane) ScheduleDetails();
            }
            btnPane.IsChecked = pane;
            body.ColumnDefinitions[0].Width = navShow ? GridLength.Auto : new GridLength(0);
            body.ColumnDefinitions[2].Width = pane ? GridLength.Auto : new GridLength(0);
            body.ColumnSpacing = 0;
            navBox.Margin = new Thickness(0, 0, navShow ? 8 : 0, 0);
            detailsBox.Margin = new Thickness(pane ? 8 : 0, 0, 0, 0);
            search.Width = width < 640 ? 160 : 240;
        }

        bool PaneVisible(double width) => w._filesPane ?? width >= 1000;

        void SetPane(bool on)
        {
            w._filesPane = on;
            w.SaveState();
            ApplyWidth(page.ActualWidth);
        }

        void ApplyColumns(double width)
        {
            bool type = width >= 700, date = width >= 540, size = width >= 380;
            if (type == showType && date == showDate && size == showSize) return;
            showType = type; showDate = date; showSize = size;
            ApplyHeaderColumns();
            if (list.ItemsPanelRoot != null)
                foreach (var c in list.ItemsPanelRoot.Children)
                    if (c is ListViewItem { ContentTemplateRoot: FrameworkElement r }) ApplyRowColumns(r);
        }

        // =====================================================================  loading

        async Task LoadAsync(string path, bool record = true, IEnumerable<string>? select = null, bool keepSel = false)
        {
            loadCts?.Cancel();
            loadCts = new CancellationTokenSource();
            var ct = loadCts.Token;
            int my = ++loadId;
            var keep = select != null ? select.ToHashSet() : keepSel ? SelectedPaths() : new HashSet<string>();
            bool newFolder = !ready || path != current;
            if (record && path != current) { back.Add(current); fwd.Clear(); }
            current = w._filesPath = path;
            ready = true;
            searchCts?.Cancel();
            searching = false;
            if (newFolder)
            {
                query = "";
                search.Text = "";
                found = null;
                folder = new();
                shown = new();
                suppressSel = true;
                list.ItemsSource = null;
                tiles.ItemsSource = null;
                suppressSel = false;
            }
            loading = true;
            failed = false;
            ringOn = false;
            UpdateChrome();
            UpdateState();
            UpdateStatus();
            UpdateCommands();
            _ = ShowRingLater(my);

            var (ok, items, err) = await w.FilesListAsync(serial, path, ct);
            if (my != loadId || !IsLive) return; // the user moved on to another folder or page
            loading = false;
            ringOn = false;
            if (!ok)
            {
                failed = true;
                failReason = w.FilesReason(path, err);
                folder = new();
                found = null;
                Rebuild();
                return;
            }
            folder = items;
            found = null;
            Rebuild(keep);
            // Keep keyboard focus on the page so shortcuts (Ctrl+V, Alt+Left…) still work after the old rows are gone.
            if (newFolder && Cur.Items.Count > 0) Cur.Focus(FocusState.Programmatic);
            else if (newFolder && stateBtn.Visibility == Visibility.Visible) stateBtn.Focus(FocusState.Programmatic);
        }

        /// <summary>The loading ring only appears when the folder takes longer than 300 ms.</summary>
        async Task ShowRingLater(int my)
        {
            await Task.Delay(300);
            if (my != loadId || !loading || !IsLive) return;
            ringOn = true;
            UpdateState();
        }

        /// <summary>Reloads what is shown: the folder, or the search results when those are showing.</summary>
        async Task RefreshAsync()
        {
            _ = RefreshStorageAsync();
            if (found != null) await SearchAsync(foundFor);
            else await LoadAsync(current, record: false, keepSel: true);
        }

        /// <summary>After a job: refresh the folder if the page is still on it.</summary>
        async Task AfterJobAsync(IEnumerable<string>? select = null)
        {
            if (!IsLive) return;
            if (found != null) await SearchAsync(foundFor);
            else await LoadAsync(current, record: false, select: select, keepSel: select == null);
            _ = RefreshStorageAsync();
        }

        async Task RefreshStorageAsync()
        {
            await w.ReadStorageAsync(serial);
            if (!IsLive) return;
            FillNav();
            UpdateChrome();
            UpdateStatus();
        }

        async Task GoBackAsync()
        {
            if (back.Count == 0) return;
            var p = back[^1];
            back.RemoveAt(back.Count - 1);
            fwd.Add(current);
            await LoadAsync(p, record: false);
        }

        async Task GoForwardAsync()
        {
            if (fwd.Count == 0) return;
            var p = fwd[^1];
            fwd.RemoveAt(fwd.Count - 1);
            back.Add(current);
            await LoadAsync(p, record: false);
        }

        async Task SearchAsync(string text)
        {
            text = text.Trim();
            searchCts?.Cancel();
            if (text.Length == 0 || loading || failed) return;
            searchCts = new CancellationTokenSource();
            var ct = searchCts.Token;
            int my = ++searchId;
            searching = true;
            UpdateStatus();
            var items = await w.FilesFindAsync(serial, current, text, ct);
            if (my != searchId || !IsLive || ct.IsCancellationRequested) return;
            searching = false;
            found = items;
            foundFor = text;
            Rebuild();
        }

        // =====================================================================  showing the entries

        /// <summary>Applies the hidden-file filter, the search text and the sort to the entries, and shows them.</summary>
        void Rebuild(IEnumerable<string>? select = null)
        {
            var keep = select != null ? select.ToHashSet() : SelectedPaths();
            IEnumerable<FileEntry> src = found ?? folder;
            if (!w._filesHidden) src = src.Where(e => !e.Name.StartsWith('.'));
            var q = query.Trim();
            if (q.Length > 0 && found == null) src = src.Where(e => e.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
            shown = w.SortEntries(src);

            suppressSel = true;
            var target = Cur;
            (Icons ? (ListViewBase)list : tiles).ItemsSource = null;
            target.ItemsSource = shown;
            if (keep.Count > 0)
            {
                FileEntry? first = null;
                foreach (var e in shown)
                    if (keep.Contains(e.Full)) { target.SelectedItems.Add(e); first ??= e; }
                if (first != null) target.ScrollIntoView(first);
            }
            suppressSel = false;

            UpdateHeaderGlyphs();
            UpdateChrome();
            UpdateState();
            UpdateStatus();
            UpdateCommands();
            ScheduleDetails();
        }

        void SetSort(string column, bool? desc = null)
        {
            if (desc != null) w._filesSortDesc = desc.Value;
            else if (w._filesSort == column) w._filesSortDesc = !w._filesSortDesc;
            else w._filesSortDesc = false;
            w._filesSort = column;
            w.SaveState();
            Rebuild();
        }

        void SetView(string view)
        {
            if (w._filesView == view) return;
            var keep = SelectedPaths();
            suppressSel = true;
            list.ItemsSource = null;
            tiles.ItemsSource = null;
            suppressSel = false;
            w._filesView = view;
            w.SaveState();
            ApplyViewVisibility();
            Rebuild(keep);
        }

        void SetHidden(bool on)
        {
            w._filesHidden = on;
            btnHidden.IsChecked = on;
            w.SaveState();
            Rebuild();
        }

        void SetCheckMode(bool on)
        {
            var mode = on ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Extended;
            list.SelectionMode = mode;
            tiles.SelectionMode = mode;
            btnSelect.IsChecked = on;
        }

        void ApplyViewVisibility()
        {
            list.Visibility = header.Visibility = Icons ? Visibility.Collapsed : Visibility.Visible;
            tiles.Visibility = Icons ? Visibility.Visible : Visibility.Collapsed;
            UpdateState();
        }

        /// <summary>What replaces the list when there is nothing to list: ring, empty folder, no results, error.</summary>
        void UpdateState()
        {
            bool hasItems = shown.Count > 0 && !failed;
            ring.IsActive = ringOn && loading;
            ring.Visibility = ring.IsActive ? Visibility.Visible : Visibility.Collapsed;
            bool showState = !loading && !hasItems;
            stateBox.Visibility = showState ? Visibility.Visible : Visibility.Collapsed;
            bool listVisible = !failed && (hasItems || loading);
            list.Visibility = listVisible && !Icons ? Visibility.Visible : Visibility.Collapsed;
            tiles.Visibility = listVisible && Icons ? Visibility.Visible : Visibility.Collapsed;
            header.Visibility = listVisible && !Icons && hasItems ? Visibility.Visible : Visibility.Collapsed;
            if (!showState) return;
            bool filtered = found != null || query.Trim().Length > 0;
            if (failed)
            {
                stateIcon.Glyph = "";
                stateTitle.Text = T("files.fail");
                stateText.Text = failReason;
                stateBtn.Content = T("files.retry");
                stateBtn.Tag = "retry";
                stateBtn.Visibility = Visibility.Visible;
            }
            else if (filtered)
            {
                stateIcon.Glyph = "";
                stateTitle.Text = T("files.search.none");
                stateText.Text = "";
                stateBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                stateIcon.Glyph = "";
                stateTitle.Text = T("files.empty");
                stateText.Text = "";
                stateBtn.Content = T("files.sendhere");
                stateBtn.Tag = "send";
                stateBtn.Visibility = w.IsWritableFolder(current) ? Visibility.Visible : Visibility.Collapsed;
            }
            stateText.Visibility = stateText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Breadcrumb, back / forward / up, search hint, highlighted place.</summary>
        void UpdateChrome()
        {
            crumbs = w.Crumbs(current);
            var labels = crumbs.Select(c => c.Label).ToList();
            if (found != null) labels.Add(T("files.search.results").Replace("{0}", foundFor));
            bar.ItemsSource = labels;
            btnUp.IsEnabled = w.ParentOf(current) != null;
            btnBack.IsEnabled = back.Count > 0;
            btnFwd.IsEnabled = fwd.Count > 0;
            search.PlaceholderText = T("files.search").Replace("{0}", crumbs[^1].Label);
            SyncNav();
        }

        void UpdateStatus()
        {
            var sel = Selected();
            string text;
            if (searching) text = T("files.searching");
            else if (loading) text = "";
            else
            {
                text = shown.Count == 1 ? T("files.count.one") : T("files.count").Replace("{0}", shown.Count.ToString());
                if (sel.Count > 0)
                {
                    long bytes = sel.Where(f => !f.IsDir).Sum(f => f.Size);
                    text += " · " + T("files.selected").Replace("{0}", sel.Count.ToString()) + (bytes > 0 ? " (" + FormatSize(bytes) + ")" : "");
                }
                if (found != null && shown.Count >= 500) text += " · " + T("files.search.cap");
            }
            statusLeft.Text = text;
            statusClear.Visibility = sel.Count > 0 && !searching ? Visibility.Visible : Visibility.Collapsed;
            var root = w.RootOf(current);
            statusRight.Text = root.Length > 0 && w._filesSpace.TryGetValue(root, out var sp) && sp.Total > 0
                ? FreeText(sp.Free, sp.Total) : "";
        }

        void UpdateCommands()
        {
            if (!ready) return;
            var sel = Selected();
            int n = sel.Count;
            bool idle = !Busy;
            bool here = !loading && !failed && found == null && w.IsWritableFolder(current);
            bool changeable = n > 0 && sel.All(f => IsInsideStorage(f.Full));
            btnNew.IsEnabled = idle && here;
            btnCut.IsEnabled = idle && changeable;
            btnCopy.IsEnabled = n > 0;
            btnPaste.IsEnabled = idle && here && ClipboardHasContent();
            btnRename.IsEnabled = idle && n == 1 && changeable;
            btnDelete.IsEnabled = idle && changeable;
            btnPull.IsEnabled = idle && n > 0;
            btnSend.IsEnabled = idle && here;
        }

        static bool ClipboardHasContent()
        {
            try
            {
                var v = Clipboard.GetContent();
                return v.Contains(ClipFormat) || v.Contains(StandardDataFormats.StorageItems);
            }
            catch { return false; }
        }

        void OnSelectionChanged()
        {
            if (suppressSel) return;
            UpdateCommands();
            UpdateStatus();
            ScheduleDetails();
        }

        // =====================================================================  keys

        void WireKeys()
        {
            // handledEventsToo: the list marks Ctrl+key presses as handled (type-ahead), so a plain KeyDown never sees Ctrl+C / Ctrl+V.
            // On the window root, not the page: focus often sits in the message bar or the bottom bar after an action.
            var onKey = new Microsoft.UI.Xaml.Input.KeyEventHandler(async (_, e) =>
            {
                if (!IsLive) return;
                // Typing in the search box or a dialog is never a file command.
                if (FocusManager.GetFocusedElement(page.XamlRoot) is TextBox or PasswordBox or RichEditBox) return;
                bool ctrl = IsCtrl, shift = IsShift, alt = IsAlt;
                var key = e.Key;
                if (ctrl && !alt && key == Windows.System.VirtualKey.C) { e.Handled = true; if (btnCopy.IsEnabled) await CopyToClipboard(cut: false); }
                else if (ctrl && !alt && key == Windows.System.VirtualKey.X) { e.Handled = true; if (btnCut.IsEnabled) await CopyToClipboard(cut: true); }
                else if (ctrl && !alt && key == Windows.System.VirtualKey.V) { e.Handled = true; if (btnPaste.IsEnabled) await PasteAsync(); }
                else if (ctrl && shift && key == Windows.System.VirtualKey.N) { e.Handled = true; if (btnNew.IsEnabled) await NewFolderAsync(); }
                else if (ctrl && !alt && (key == Windows.System.VirtualKey.F || key == Windows.System.VirtualKey.E)) { e.Handled = true; search.Focus(FocusState.Keyboard); }
                else if (key == Windows.System.VirtualKey.F5) { e.Handled = true; await RefreshAsync(); }
                else if (key == Windows.System.VirtualKey.F2) { e.Handled = true; if (btnRename.IsEnabled) await RenameAsync(); }
                else if (key == Windows.System.VirtualKey.Delete) { e.Handled = true; if (btnDelete.IsEnabled) await DeleteAsync(); }
                else if (alt && key == Windows.System.VirtualKey.Left) { e.Handled = true; await GoBackAsync(); }
                else if (alt && key == Windows.System.VirtualKey.Right) { e.Handled = true; await GoForwardAsync(); }
                else if (alt && key == Windows.System.VirtualKey.Up) { e.Handled = true; if (w.ParentOf(current) is { } up) await LoadAsync(up); }
                else if (!ctrl && !alt && key == Windows.System.VirtualKey.Back) { e.Handled = true; await GoBackAsync(); }
                else if (!ctrl && !alt && key == Windows.System.VirtualKey.Enter && e.OriginalSource is SelectorItem)
                {
                    e.Handled = true;
                    var sel = Selected();
                    if (sel.Count == 1) await OpenEntryAsync(sel[0]);
                }
            });
            page.Loaded += (_, _) => w.Root.AddHandler(UIElement.KeyDownEvent, onKey, true);
            page.Unloaded += (_, _) => w.Root.RemoveHandler(UIElement.KeyDownEvent, onKey);
            search.KeyDown += (_, e) =>
            {
                if (e.Key != Windows.System.VirtualKey.Escape) return;
                e.Handled = true;
                search.Text = "";
                query = "";
                found = null;
                searching = false;
                searchCts?.Cancel();
                Rebuild();
                Cur.Focus(FocusState.Programmatic);
            };
        }
    }
}
