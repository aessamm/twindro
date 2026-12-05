using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using static Twindro.L;

namespace Twindro;

// Phone files, part 5: the places pane, the context menus and the details pane.
public sealed partial class MainWindow
{
    sealed partial class FilesCtl
    {
        // =====================================================================  places pane

        List<NavTarget> Places() => new()
        {
            new("", T("files.root"), new[] { PhoneRoot }, () => Task.FromResult(PhoneRoot), PhoneRoot),
            new("", T("files.camera"), new[] { "/sdcard/DCIM/Camera" }, () => Task.FromResult("/sdcard/DCIM/Camera")),
            new("", T("files.screens"), new[] { "/sdcard/DCIM/Screenshots", "/sdcard/Pictures/Screenshots" }, ResolveScreenshotsAsync),
            new("", T("files.downloads"), new[] { "/sdcard/Download" }, () => Task.FromResult("/sdcard/Download")),
            new("", T("files.docs"), new[] { "/sdcard/Documents" }, () => Task.FromResult("/sdcard/Documents")),
            new("", T("files.pictures"), new[] { "/sdcard/Pictures" }, () => Task.FromResult("/sdcard/Pictures")),
            new("", T("files.music"), new[] { "/sdcard/Music" }, () => Task.FromResult("/sdcard/Music")),
            new("", T("files.movies"), new[] { "/sdcard/Movies" }, () => Task.FromResult("/sdcard/Movies")),
            new("", T("files.whatsapp"), new[] { "/sdcard/Android/media/com.whatsapp/WhatsApp/Media" }, () => Task.FromResult("/sdcard/Android/media/com.whatsapp/WhatsApp/Media")),
        };

        async Task<string> ResolveScreenshotsAsync()
        {
            // Phones keep screenshots in one of two places, depending on the maker.
            const string first = "/sdcard/DCIM/Screenshots", second = "/sdcard/Pictures/Screenshots";
            var (code, _) = await w.PhoneShell(serial, "[ -d " + ShQuote(first) + " ]");
            return code == 0 ? first : second;
        }

        List<NavTarget> Storages()
        {
            var l = new List<NavTarget> { new("", T("files.internal"), Array.Empty<string>(), () => Task.FromResult(PhoneRoot), PhoneRoot) };
            foreach (var v in w._filesVolumes)
            {
                var path = v.Path;
                l.Add(new NavTarget("", v.Label, Array.Empty<string>(), () => Task.FromResult(path), path));
            }
            return l;
        }

        async Task GoPlaceAsync(NavTarget t) => await LoadAsync(await t.Resolve());

        Border BuildNav()
        {
            navStack = new StackPanel { Spacing = 2 };
            FillNav();
            return new Border
            {
                Style = St("Card"), Width = 210, Padding = new Thickness(6, 8, 6, 8),
                Child = new ScrollViewer { Content = navStack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
        }

        ListView NavList(IEnumerable<NavTarget> targets, bool withSpace)
        {
            var lv = new ListView { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
            foreach (var t in targets)
            {
                var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 4, 2, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new FontIcon { Glyph = t.Glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
                var texts = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
                texts.Children.Add(new TextBlock { Text = t.Label, TextTrimming = TextTrimming.CharacterEllipsis });
                if (withSpace && t.Root.Length > 0 && w._filesSpace.TryGetValue(t.Root, out var sp) && sp.Total > 0)
                {
                    texts.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = 100.0 * (sp.Total - sp.Free) / sp.Total, Height = 4 });
                    var free = Tx(FreeText(sp.Free, sp.Total), "Secondary"); // wraps: the pane is narrow and Arabic is longer
                    free.TextReadingOrder = TextReadingOrder.UseFlowDirection;
                    texts.Children.Add(free);
                }
                Grid.SetColumn(texts, 1);
                row.Children.Add(texts);
                row.Tag = t;
                var item = new ListViewItem { Content = row, Tag = t, MinHeight = 36 };
                AutomationProperties.SetName(item, t.Label);
                lv.Items.Add(item);
            }
            lv.ItemClick += async (_, e) =>
            {
                if ((e.ClickedItem as FrameworkElement)?.Tag is NavTarget t) await GoPlaceAsync(t);
            };
            return lv;
        }

        void FillNav()
        {
            navStack.Children.Clear();
            navStack.Children.Add(NavHeader(T("files.places")));
            placeList = NavList(Places(), withSpace: false);
            navStack.Children.Add(placeList);
            navStack.Children.Add(NavHeader(T("files.storage")));
            storageList = NavList(Storages(), withSpace: true);
            navStack.Children.Add(storageList);
            SyncNav();
        }

        static TextBlock NavHeader(string text)
        {
            var t = Tx(text, "Secondary");
            t.Margin = new Thickness(8, 8, 0, 2);
            return t;
        }

        /// <summary>Highlights the place (or storage) the current folder belongs to.</summary>
        void SyncNav()
        {
            if (placeList == null || storageList == null) return;
            // The most specific place that contains the folder; otherwise the storage (an SD card) it is on.
            ListViewItem? best = null;
            int bestLen = -1;
            foreach (ListViewItem it in placeList.Items)
                foreach (var m in ((NavTarget)it.Tag).Match)
                    if ((current == m || current.StartsWith(m + "/", StringComparison.Ordinal)) && m.Length > bestLen) { best = it; bestLen = m.Length; }
            ListViewItem? vol = null;
            if (best == null)
            {
                var root = w.RootOf(current);
                foreach (ListViewItem it in storageList.Items)
                    if (root.Length > 0 && ((NavTarget)it.Tag).Root == root) vol = it;
            }
            placeList.SelectedItem = best;
            storageList.SelectedItem = vol;
        }

        /// <summary>The same places as a drop-down for narrow windows.</summary>
        void FillPlacesMenu(MenuFlyout menu)
        {
            menu.Items.Clear();
            foreach (var t in Places().Concat(w._filesVolumes.Select(v => new NavTarget("", v.Label, Array.Empty<string>(), () => Task.FromResult(v.Path), v.Path))))
            {
                var target = t;
                var item = new MenuFlyoutItem { Text = t.Label, Icon = new FontIcon { Glyph = t.Glyph } };
                item.Click += async (_, _) => await GoPlaceAsync(target);
                menu.Items.Add(item);
            }
        }

        // =====================================================================  menus

        MenuFlyoutItem MenuItem(string text, string glyph, Func<Task> action, bool enabled = true, string? keys = null)
        {
            var mi = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph }, IsEnabled = enabled };
            if (keys != null) mi.KeyboardAcceleratorTextOverride = keys;
            mi.Click += async (_, _) => await action();
            return mi;
        }

        MenuFlyout SortFlyout()
        {
            var f = new MenuFlyout();
            f.Opening += (_, _) => { f.Items.Clear(); FillSortItems(f.Items); };
            return f;
        }

        MenuFlyout ViewFlyout()
        {
            var f = new MenuFlyout();
            f.Opening += (_, _) => { f.Items.Clear(); FillViewItems(f.Items); };
            return f;
        }

        void FillSortItems(IList<MenuFlyoutItemBase> items)
        {
            RadioMenuFlyoutItem Radio(string text, string group, bool on, Action act)
            {
                var r = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = on };
                r.Click += (_, _) => act();
                return r;
            }
            foreach (var (col, key) in new[] { ("name", "files.sort.name"), ("date", "files.sort.date"), ("type", "files.sort.type"), ("size", "files.sort.size") })
            {
                var c = col;
                items.Add(Radio(T(key), "sort", w._filesSort == c, () => SetSort(c, w._filesSortDesc)));
            }
            items.Add(new MenuFlyoutSeparator());
            items.Add(Radio(T("files.sort.asc"), "dir", !w._filesSortDesc, () => SetSort(w._filesSort, false)));
            items.Add(Radio(T("files.sort.desc"), "dir", w._filesSortDesc, () => SetSort(w._filesSort, true)));
        }

        void FillViewItems(IList<MenuFlyoutItemBase> items)
        {
            RadioMenuFlyoutItem Radio(string text, string view)
            {
                var r = new RadioMenuFlyoutItem { Text = text, GroupName = "view", IsChecked = w._filesView == view };
                r.Click += (_, _) => SetView(view);
                return r;
            }
            items.Add(Radio(T("files.view.details"), "details"));
            items.Add(Radio(T("files.view.icons"), "icons"));
        }

        void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
        {
            var clicked = ItemUnder(e.OriginalSource);
            bool hasPoint = e.TryGetPosition(content, out var point);
            if (!hasPoint && clicked == null && Selected().Count > 0) clicked = Selected()[0]; // the menu key: act on the selection
            e.Handled = true;
            MenuFlyout menu;
            if (clicked != null)
            {
                if (!Cur.SelectedItems.Contains(clicked)) { Cur.SelectedItems.Clear(); Cur.SelectedItems.Add(clicked); }
                menu = ItemMenu(clicked);
            }
            else menu = EmptyMenu();
            if (hasPoint) menu.ShowAt(content, new FlyoutShowOptions { Position = point });
            else if (clicked != null && Cur.ContainerFromItem(clicked) is FrameworkElement fe) menu.ShowAt(fe);
            else menu.ShowAt(content);
        }

        MenuFlyout ItemMenu(FileEntry clicked)
        {
            var sel = Selected();
            var menu = new MenuFlyout();
            bool idle = !Busy;
            bool single = sel.Count == 1;
            bool changeable = sel.Count > 0 && sel.All(f => IsInsideStorage(f.Full));
            bool here = !loading && !failed && found == null && w.IsWritableFolder(current);
            if (single)
            {
                var f = sel[0];
                menu.Items.Add(MenuItem(T("files.open"), "", () => OpenEntryAsync(f)));
                if (!f.IsDir && !ProgramExt.Contains(System.IO.Path.GetExtension(f.Name)))
                    menu.Items.Add(MenuItem(T("files.openwith"), "", () => OpenWithAsync(f), idle));
                if (!f.IsDir && System.IO.Path.GetExtension(f.Name).Equals(".apk", StringComparison.OrdinalIgnoreCase))
                    menu.Items.Add(MenuItem(T("files.install"), "", () => InstallAsync(f), idle));
                menu.Items.Add(new MenuFlyoutSeparator());
            }
            menu.Items.Add(MenuItem(T("files.pull"), "", () => PullPickedAsync(sel), idle));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(T("files.cut"), "", () => CopyToClipboard(cut: true), idle && changeable, "Ctrl+X"));
            menu.Items.Add(MenuItem(T("files.copy"), "", () => CopyToClipboard(cut: false), true, "Ctrl+C"));
            // On a folder row the paste goes into that folder; on a file row, into the open folder.
            bool intoFolder = single && sel[0].IsDir;
            menu.Items.Add(MenuItem(T("files.paste"), "", () => PasteAsync(intoFolder ? sel[0].Full : null),
                idle && ClipboardHasContent() && (intoFolder ? w.IsWritableFolder(sel[0].Full) : here), "Ctrl+V"));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(T("files.rename"), "", RenameAsync, idle && single && changeable, "F2"));
            menu.Items.Add(MenuItem(T("files.delete"), "", DeleteAsync, idle && changeable, "Del"));
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(T("files.props"), "", () => { SetPane(true); return Task.CompletedTask; }));
            return menu;
        }

        MenuFlyout EmptyMenu()
        {
            var menu = new MenuFlyout();
            bool idle = !Busy;
            bool here = !loading && !failed && found == null && w.IsWritableFolder(current);
            menu.Items.Add(MenuItem(T("files.newfolder"), "", NewFolderAsync, idle && here, "Ctrl+Shift+N"));
            menu.Items.Add(MenuItem(T("files.paste"), "", () => PasteAsync(), idle && here && ClipboardHasContent(), "Ctrl+V"));
            menu.Items.Add(MenuItem(T("files.sendhere") + "…", "", SendPickedAsync, idle && here));
            menu.Items.Add(new MenuFlyoutSeparator());
            var sort = new MenuFlyoutSubItem { Text = T("files.sort"), Icon = new FontIcon { Glyph = "" } };
            FillSortItems(sort.Items);
            var view = new MenuFlyoutSubItem { Text = T("files.view"), Icon = new FontIcon { Glyph = "" } };
            FillViewItems(view.Items);
            menu.Items.Add(sort);
            menu.Items.Add(view);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(MenuItem(T("files.refresh"), "", RefreshAsync, true, "F5"));
            var hidden = new ToggleMenuFlyoutItem { Text = T("files.hidden"), IsChecked = w._filesHidden };
            hidden.Click += (_, _) => SetHidden(hidden.IsChecked);
            menu.Items.Add(hidden);
            return menu;
        }

        // =====================================================================  details pane

        Border BuildDetails()
        {
            dImg = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
            dIcon = new FontIcon { FontSize = 72, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            dText = new TextBlock
            {
                FontFamily = new FontFamily("Consolas"), FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxLines = 12,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(10), Visibility = Visibility.Collapsed,
                TextReadingOrder = TextReadingOrder.DetectFromContent,
            };
            var previewGrid = new Grid();
            previewGrid.Children.Add(dIcon);
            previewGrid.Children.Add(dImg);
            previewGrid.Children.Add(dText);
            dPreview = new Border { Height = 170, CornerRadius = new CornerRadius(6), Child = previewGrid };
            dName = new TextBlock { Style = St("BodyStrongTextBlockStyle"), TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent, IsTextSelectionEnabled = true };
            dKind = Tx("", "Secondary");
            dFacts = new StackPanel { Spacing = 0 };
            dOpen = new Button { Content = T("files.open"), HorizontalAlignment = HorizontalAlignment.Stretch };
            dPull = new Button { Content = T("files.pull"), HorizontalAlignment = HorizontalAlignment.Stretch };
            dOpen.Click += async (_, _) => { if (Selected() is { Count: 1 } s) await OpenEntryAsync(s[0]); };
            dPull.Click += async (_, _) => await PullPickedAsync();
            dActions = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
            dActions.Children.Add(dOpen);
            dActions.Children.Add(dPull);

            var stack = new StackPanel { Spacing = 4 };
            stack.Children.Add(dPreview);
            stack.Children.Add(dName);
            stack.Children.Add(dKind);
            stack.Children.Add(dFacts);
            stack.Children.Add(dActions);
            return new Border
            {
                Style = St("Card"), Width = 280, Padding = new Thickness(14, 12, 14, 12), Visibility = Visibility.Collapsed,
                Child = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
        }

        async void ScheduleDetails()
        {
            detailsCts?.Cancel();
            if (!IsLive || detailsBox.Visibility != Visibility.Visible) return;
            var cts = detailsCts = new CancellationTokenSource();
            try
            {
                await Task.Delay(120, cts.Token); // while the user is still clicking around, wait
                await ShowDetailsAsync(Selected(), cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { w.Log("[files] " + ex.Message); }
        }

        TextBlock Fact(string label, string value, bool path = false)
        {
            var l = Tx(label, "Secondary");
            l.Margin = new Thickness(0, 8, 0, 0);
            var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, TextReadingOrder = TextReadingOrder.DetectFromContent };
            if (path) { v.FlowDirection = FlowDirection.LeftToRight; v.HorizontalAlignment = HorizontalAlignment.Left; }
            dFacts.Children.Add(l);
            dFacts.Children.Add(v);
            return v;
        }

        void ShowIcon(FKind kind)
        {
            dIcon.Glyph = KindGlyph(kind);
            dIcon.Foreground = KindBrush(kind, Dark);
            dIcon.Visibility = Visibility.Visible;
            dImg.Visibility = Visibility.Collapsed;
            dImg.Source = null;
            dText.Visibility = Visibility.Collapsed;
        }

        async Task ShowDetailsAsync(List<FileEntry> sel, CancellationToken ct)
        {
            dFacts.Children.Clear();
            dActions.Visibility = sel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            dOpen.Visibility = sel.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
            dPreview.Background = new SolidColorBrush(Dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(18, 0, 0, 0));

            if (sel.Count == 0)
            {
                ShowIcon(FKind.Folder);
                dName.Text = crumbs[^1].Label;
                dKind.Text = T("files.t.folder");
                Fact(T("files.d.items"), shown.Count.ToString());
                Fact(T("files.d.location"), current, path: true);
                return;
            }
            if (sel.Count > 1)
            {
                ShowIcon(FKind.Other);
                dName.Text = T("files.selected").Replace("{0}", sel.Count.ToString());
                dKind.Text = "";
                var folders = sel.Where(f => f.IsDir).ToList();
                long bytes = sel.Where(f => !f.IsDir).Sum(f => f.Size);
                var sizeText = Fact(T("files.d.size"), folders.Count > 0 ? T("files.d.calc") : FormatSize(bytes));
                foreach (var d in folders)
                {
                    var (_, b) = await w.FilesFolderStatsAsync(serial, d.Full, ct);
                    ct.ThrowIfCancellationRequested();
                    bytes += b ?? 0;
                }
                sizeText.Text = FormatSize(bytes);
                return;
            }

            var f1 = sel[0];
            var kind = KindOf(f1);
            ShowIcon(kind);
            dName.Text = f1.Name;
            dKind.Text = TypeName(f1);
            TextBlock? sizeBlock = null, itemsBlock = null;
            if (f1.IsDir)
            {
                itemsBlock = Fact(T("files.d.items"), T("files.d.calc"));
                sizeBlock = Fact(T("files.d.size"), T("files.d.calc"));
            }
            else Fact(T("files.d.size"), FormatSize(f1.Size));
            Fact(T("files.d.modified"), FormatDate(f1.Date));
            Fact(T("files.d.location"), f1.Dir, path: true);

            if (f1.IsDir)
            {
                var (n, b) = await w.FilesFolderStatsAsync(serial, f1.Full, ct);
                ct.ThrowIfCancellationRequested();
                itemsBlock!.Text = n?.ToString() ?? "";
                sizeBlock!.Text = b is long bb ? FormatSize(bb) : "";
            }
            else if (kind == FKind.Image && f1.Size <= MaxThumbBytes)
            {
                var file = await w.GetThumbAsync(serial, f1, () => !ct.IsCancellationRequested);
                ct.ThrowIfCancellationRequested();
                if (file != null)
                {
                    ShowImage(dImg, file, 560, () => ShowIcon(kind));
                    dImg.Visibility = Visibility.Visible;
                    dIcon.Visibility = Visibility.Collapsed;
                }
            }
            else if (TextExt.Contains(System.IO.Path.GetExtension(f1.Name)) && f1.Size > 0)
            {
                var (code, text) = await w.PhoneShell(serial, "head -c 8192 " + ShQuote(f1.Full), ct);
                ct.ThrowIfCancellationRequested();
                if (code == 0 && text.Length > 0)
                {
                    dText.Text = text.Replace("\0", "") + (f1.Size > 8192 ? "\n…" : "");
                    dText.Visibility = Visibility.Visible;
                    dIcon.Visibility = Visibility.Collapsed;
                }
            }
        }
    }
}
