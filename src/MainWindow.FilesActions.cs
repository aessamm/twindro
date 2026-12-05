using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using static Twindro.L;

namespace Twindro;

// Phone files, part 6: what the page does when the user acts (open, paste, send, delete, rename, drag and drop).
public sealed partial class MainWindow
{
    // =====================================================================  page actions

    sealed partial class FilesCtl
    {
        enum Choice { Replace, Both, Skip }

        List<FileEntry>? dragging;   // the rows being dragged out of this list
        bool quickBusy;              // a short job (new folder, rename) is running

        bool Busy => w._filesJob != null || dialogOpen || quickBusy;

        // ---- dialogs

        ContentDialog NewDialog(string title, object content) => new()
        {
            XamlRoot = w.Root.XamlRoot,
            RequestedTheme = w.Root.ActualTheme,
            FlowDirection = w.Root.FlowDirection,
            Title = title,
            Content = content,
        };

        async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dlg)
        {
            if (dialogOpen) return ContentDialogResult.None; // only one dialog at a time
            dialogOpen = true;
            UpdateCommands();
            try { return await dlg.ShowAsync(); }
            finally { dialogOpen = false; if (IsLive) UpdateCommands(); }
        }

        /// <summary>Asks for a name. validate returns null when fine, "" to just disable OK, or a message to show.</summary>
        async Task<string?> AskNameAsync(string title, string initial, string okText, Func<string, string?> validate, bool selectStem)
        {
            var tb = new TextBox { Text = initial, MinWidth = 300, TextReadingOrder = TextReadingOrder.DetectFromContent };
            AutomationPropertiesName(tb, title);
            var err = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = Application.Current.Resources.TryGetValue("SystemFillColorCriticalBrush", out var red) && red is Brush rb ? rb : new SolidColorBrush(Microsoft.UI.Colors.Red) };
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(tb);
            body.Children.Add(err);
            var dlg = NewDialog(title, body);
            dlg.PrimaryButtonText = okText;
            dlg.CloseButtonText = T("cancel");
            dlg.DefaultButton = ContentDialogButton.Primary;
            void Check()
            {
                var problem = validate(tb.Text.Trim());
                dlg.IsPrimaryButtonEnabled = problem == null;
                err.Text = problem ?? "";
                err.Visibility = string.IsNullOrEmpty(problem) ? Visibility.Collapsed : Visibility.Visible;
            }
            tb.TextChanged += (_, _) => Check();
            Check();
            dlg.Opened += (_, _) =>
            {
                tb.Focus(FocusState.Programmatic);
                var stem = selectStem ? initial.Length - System.IO.Path.GetExtension(initial).Length : initial.Length;
                tb.Select(0, Math.Max(0, stem));
            };
            return await ShowDialogAsync(dlg) == ContentDialogResult.Primary ? tb.Text.Trim() : null;
        }

        static void AutomationPropertiesName(DependencyObject o, string name) => AutomationProperties.SetName(o, name);

        string? ValidateName(string name, string? old, HashSet<string> taken)
        {
            if (name.Length == 0) return "";
            if (old != null && name == old) return "";
            if (name.Contains('/') || name.Contains('\0')) return T("files.err.slash");
            if (name is "." or "..") return T("files.err.empty");
            var clash = taken.Contains(name) && !(old != null && string.Equals(name, old, StringComparison.OrdinalIgnoreCase));
            return clash ? T("files.err.exists") : null;
        }

        async Task<(Choice, bool)> AskConflictAsync(string name)
        {
            var rest = new CheckBox { Content = T("files.conf.all") };
            var body = new StackPanel { Spacing = 12 };
            body.Children.Add(new TextBlock { Text = T("files.conf.body"), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(rest);
            var dlg = NewDialog(T("files.conf.title").Replace("{0}", name), body);
            dlg.PrimaryButtonText = T("files.conf.replace");
            dlg.SecondaryButtonText = T("files.conf.both");
            dlg.CloseButtonText = T("files.conf.skip");
            dlg.DefaultButton = ContentDialogButton.Secondary; // the choice that destroys nothing
            var r = await ShowDialogAsync(dlg);
            var choice = r switch { ContentDialogResult.Primary => Choice.Replace, ContentDialogResult.Secondary => Choice.Both, _ => Choice.Skip };
            return (choice, rest.IsChecked == true);
        }

        /// <summary>Goes through the items; for each name already in the folder asks Replace / Keep both / Skip. Returns what to do.</summary>
        async Task<List<(T Item, string Name, bool Replace)>> ResolveAsync<T>(List<(T Item, string Name, bool IsDir)> items, HashSet<string> existing)
        {
            var result = new List<(T, string, bool)>();
            Choice? all = null;
            foreach (var (item, name, isDir) in items)
            {
                if (!existing.Contains(name)) { result.Add((item, name, false)); existing.Add(name); continue; }
                Choice c;
                if (all != null) c = all.Value;
                else
                {
                    bool rest;
                    (c, rest) = await AskConflictAsync(name);
                    if (rest) all = c;
                }
                if (c == Choice.Replace) result.Add((item, name, true));
                else if (c == Choice.Both)
                {
                    var unique = UniqueName(name, existing, isDir);
                    existing.Add(unique);
                    result.Add((item, unique, false));
                }
            }
            return result;
        }

        // ---- open

        async Task OpenEntryAsync(FileEntry f)
        {
            if (f.IsDir) { await LoadAsync(f.Full); return; }
            if (w._filesJob != null) { w.ShowInfo(InfoBarSeverity.Informational, T("files.busy"), ""); return; }
            await w.FilesOpenJob(serial, f, openWith: false);
        }

        async Task OpenWithAsync(FileEntry f)
        {
            if (w._filesJob != null) { w.ShowInfo(InfoBarSeverity.Informational, T("files.busy"), ""); return; }
            await w.FilesOpenJob(serial, f, openWith: true);
        }

        async Task InstallAsync(FileEntry f)
        {
            if (Busy) return;
            await w.FilesInstallJob(serial, f);
        }

        // ---- clipboard

        /// <summary>Copy or cut: a private entry for pasting inside Twindro, and the files themselves (made when Explorer asks) for pasting in Windows.</summary>
        Task CopyToClipboard(bool cut)
        {
            var sel = Selected();
            if (sel.Count == 0 || (cut && !sel.All(f => IsInsideStorage(f.Full)))) return Task.CompletedTask;
            var paths = sel.Select(f => f.Full).ToList();
            var data = new DataPackage { RequestedOperation = cut ? DataPackageOperation.Move : DataPackageOperation.Copy };
            data.SetData(ClipFormat, JsonSerializer.Serialize(new ClipData(serial, cut ? "cut" : "copy", paths)));
            data.SetDataProvider(StandardDataFormats.StorageItems, request => ProvideStorageItems(request, paths));
            // Kept out of clipboard history and cloud sync: those read every format at once, which would pull all the files right away.
            try { Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }); }
            catch (Exception ex) { w.Log("[clipboard] " + ex.Message); return Task.CompletedTask; }
            w._clipSerial = serial;
            w._clipOp = cut ? "cut" : "copy";
            w._clipPaths = paths.ToHashSet();
            RefreshOpacity();
            UpdateCommands();
            return Task.CompletedTask;
        }

        async void ProvideStorageItems(DataProviderRequest request, List<string> paths)
        {
            var deferral = request.GetDeferral();
            try { request.SetData(await w.FilesRenderAsync(serial, paths)); }
            catch (Exception ex) { w.Log("[clipboard] " + ex.Message); }
            finally { deferral.Complete(); }
        }

        /// <summary>Paste into the current folder (or into the given folder). Twindro's own copy is done on the phone; files from Windows are sent.</summary>
        async Task PasteAsync(string? into = null)
        {
            var dest = into ?? current;
            if (Busy || !w.IsWritableFolder(dest)) return;
            try
            {
                var view = Clipboard.GetContent();
                // Our own entry: the paths are kept in memory (reading the package back can wait on its delayed file contents).
                if (view.Contains(ClipFormat))
                {
                    if (w._clipSerial == serial && w._clipPaths is { Count: > 0 } paths)
                        await PhoneTransferAsync(paths.ToList(), w._clipOp == "cut", dest);
                    return;
                }
                if (view.Contains(StandardDataFormats.StorageItems))
                {
                    var items = await view.GetStorageItemsAsync();
                    await SendAsync(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList(), dest);
                }
            }
            catch (Exception ex) { w.Log("[clipboard] " + ex.Message); w.ShowInfo(InfoBarSeverity.Error, T("files.paste.nothing"), ex.Message); }
        }

        /// <summary>Copies or moves phone items into a phone folder, asking about names that are already there.</summary>
        async Task PhoneTransferAsync(List<string> paths, bool move, string dest)
        {
            if (Busy || !w.IsWritableFolder(dest)) return;
            var d = dest.TrimEnd('/');
            var candidates = new List<(string Item, string Name, bool IsDir)>();
            foreach (var p in paths)
            {
                if (d == p.TrimEnd('/') || d.StartsWith(p.TrimEnd('/') + "/", StringComparison.Ordinal))
                {
                    w.ShowInfo(InfoBarSeverity.Warning, T("files.into.self"), "");
                    continue;
                }
                if (move && DirOf(p) == d) continue; // already there
                var known = folder.FirstOrDefault(e => e.Full == p) ?? found?.FirstOrDefault(e => e.Full == p);
                candidates.Add((p, Leaf(p), known?.IsDir ?? false));
            }
            if (candidates.Count == 0) return;
            var plan = await ResolveAsync(candidates, await w.FilesNamesAsync(serial, dest));
            plan = plan.Where(x => !(x.Replace && x.Item.TrimEnd('/') == d + "/" + x.Name)).ToList(); // replacing a thing with itself would delete it
            if (plan.Count == 0) return;
            bool ok = await w.FilesTransferJob(serial, plan.Select(x => new TransferItem(x.Item, x.Name, x.Replace)).ToList(), move, dest);
            if (move && ok)
            {
                try { Clipboard.Clear(); } catch { }
                w._clipPaths = new();
                w._clipOp = "";
            }
            await AfterJobAsync(plan.Select(x => d + "/" + x.Name));
        }

        // ---- computer <-> phone

        async Task SendPickedAsync()
        {
            if (Busy) return;
            IReadOnlyList<StorageFile>? files;
            dialogOpen = true;
            UpdateCommands();
            try { files = await w.NewOpenPicker("*").PickMultipleFilesAsync(); }
            finally { dialogOpen = false; UpdateCommands(); }
            if (files == null || files.Count == 0) return;
            await SendAsync(files.Select(f => f.Path).ToList(), current);
        }

        /// <summary>Sends computer files and folders into a phone folder, asking about names that are already there.</summary>
        async Task SendAsync(List<string> localPaths, string dest)
        {
            if (localPaths.Count == 0 || Busy || !w.IsWritableFolder(dest)) return;
            var candidates = localPaths
                .Select(p => (Item: p, Name: System.IO.Path.GetFileName(p.TrimEnd('\\', '/')), IsDir: Directory.Exists(p)))
                .Where(c => c.Name.Length > 0).ToList();
            var plan = await ResolveAsync(candidates, await w.FilesNamesAsync(serial, dest));
            if (plan.Count == 0) return;
            await w.FilesPushJob(serial, plan.Select(x => (x.Item, x.Name)).ToList(), dest);
            await AfterJobAsync();
        }

        async Task PullPickedAsync(List<FileEntry>? items = null)
        {
            items ??= Selected();
            if (items.Count == 0 || Busy) return;
            StorageFolder? target;
            dialogOpen = true;
            UpdateCommands();
            try
            {
                var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
                WinRT.Interop.InitializeWithWindow.Initialize(picker, w._hwnd);
                picker.FileTypeFilter.Add("*");
                target = await picker.PickSingleFolderAsync();
            }
            finally { dialogOpen = false; UpdateCommands(); }
            if (target == null) return;
            await w.FilesPullJob(serial, items, target.Path);
        }

        // ---- delete, rename, new folder

        async Task DeleteAsync()
        {
            var sel = Selected();
            if (sel.Count == 0 || Busy || !sel.All(f => IsInsideStorage(f.Full))) return;
            var body = new StackPanel { Spacing = 12 };
            var names = string.Join("\n", sel.Take(5).Select(f => f.Name));
            if (sel.Count > 5) names += "\n" + T("files.del.more").Replace("{0}", (sel.Count - 5).ToString());
            body.Children.Add(new TextBlock { Text = names, TextWrapping = TextWrapping.Wrap, Style = St("BodyStrongTextBlockStyle"), TextReadingOrder = TextReadingOrder.DetectFromContent });
            body.Children.Add(new TextBlock { Text = T("files.del.warn"), TextWrapping = TextWrapping.Wrap });
            var dlg = NewDialog(T("files.del.title"), body);
            dlg.PrimaryButtonText = T("files.delete");
            dlg.CloseButtonText = T("cancel");
            dlg.DefaultButton = ContentDialogButton.Close; // Enter must not delete
            if (await ShowDialogAsync(dlg) != ContentDialogResult.Primary) return;
            await w.FilesDeleteJob(serial, sel);
            await AfterJobAsync();
        }

        async Task RenameAsync()
        {
            var sel = Selected();
            if (sel.Count != 1 || Busy || !IsInsideStorage(sel[0].Full)) return;
            var f = sel[0];
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in folder) taken.Add(e.Name);
            if (found != null) taken = await w.FilesNamesAsync(serial, f.Dir);
            var name = await AskNameAsync(T("files.rename"), f.Name, T("files.rename"), n => ValidateName(n, f.Name, taken), selectStem: !f.IsDir);
            if (name == null) return;
            quickBusy = true;
            UpdateCommands();
            var target = f.Dir.TrimEnd('/') + "/" + name;
            try
            {
                var (code, output) = await w.PhoneShell(serial, $"mv {ShQuote(f.Full)} {ShQuote(target)}", quiet: false);
                if (code != 0) { w.ShowAdbError(T("files.rename.fail").Replace("{0}", f.Name), output); return; }
            }
            finally { quickBusy = false; if (IsLive) UpdateCommands(); }
            await AfterJobAsync(new[] { target });
        }

        async Task NewFolderAsync()
        {
            if (Busy || !w.IsWritableFolder(current) || found != null) return;
            var taken = new HashSet<string>(folder.Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
            var initial = taken.Contains(T("files.newfolder")) ? UniqueName(T("files.newfolder"), taken, true) : T("files.newfolder");
            var name = await AskNameAsync(T("files.newfolder"), initial, T("files.create"), n => ValidateName(n, null, taken), selectStem: false);
            if (name == null) return;
            quickBusy = true;
            UpdateCommands();
            var target = current.TrimEnd('/') + "/" + name;
            try
            {
                var (code, output) = await w.PhoneShell(serial, "mkdir " + ShQuote(target), quiet: false);
                if (code != 0) { w.ShowAdbError(T("files.new.fail"), output); return; }
            }
            finally { quickBusy = false; if (IsLive) UpdateCommands(); }
            await AfterJobAsync(new[] { target });
        }

        // ---- drag and drop

        void WireDrop()
        {
            foreach (var lv in new ListViewBase[] { list, tiles })
            {
                lv.CanDragItems = true;
                lv.DragItemsStarting += OnDragStarting;
                lv.DragItemsCompleted += (_, _) => dragging = null;
            }
            content.AllowDrop = true;
            content.DragOver += OnDragOver;
            content.Drop += OnDrop;
        }

        void OnDragStarting(object sender, DragItemsStartingEventArgs e)
        {
            var items = e.Items.OfType<FileEntry>().ToList();
            if (items.Count == 0) { e.Cancel = true; return; }
            dragging = items;
            var paths = items.Select(f => f.Full).ToList();
            e.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Move;
            e.Data.SetData(ClipFormat, JsonSerializer.Serialize(new ClipData(serial, "copy", paths)));
            e.Data.SetDataProvider(StandardDataFormats.StorageItems, request => ProvideStorageItems(request, paths));
        }

        /// <summary>The folder row under the pointer, if any.</summary>
        FileEntry? FolderUnder(object source) => ItemUnder(source) is { IsDir: true } f ? f : null;

        bool CanMoveInto(FileEntry? target) =>
            dragging != null && target != null && w._filesJob == null && !dialogOpen
            && dragging.All(d => IsInsideStorage(d.Full) && d.Full != target.Full && !target.Full.StartsWith(d.Full + "/", StringComparison.Ordinal))
            && dragging.Any(d => DirOf(d.Full) != target.Full)
            && w.IsWritableFolder(target.Full);

        bool CanSendInto(string dest) => w._filesJob == null && !dialogOpen && !loading && !failed && found == null && w.IsWritableFolder(dest);

        void OnDragOver(object sender, DragEventArgs e)
        {
            var target = FolderUnder(e.OriginalSource);
            e.AcceptedOperation = DataPackageOperation.None;
            if (dragging != null)
            {
                if (CanMoveInto(target))
                {
                    e.AcceptedOperation = DataPackageOperation.Move;
                    e.DragUIOverride.Caption = T("files.drop.move").Replace("{0}", target!.Name);
                }
            }
            else if (e.DataView.Contains(StandardDataFormats.StorageItems) && CanSendInto(target?.Full ?? current))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = T("files.drop.send").Replace("{0}", target?.Name ?? crumbs[^1].Label);
            }
            e.Handled = true;
        }

        async void OnDrop(object sender, DragEventArgs e)
        {
            var target = FolderUnder(e.OriginalSource);
            if (dragging != null)
            {
                if (!CanMoveInto(target)) return;
                var paths = dragging.Select(f => f.Full).ToList();
                dragging = null;
                await PhoneTransferAsync(paths, move: true, target!.Full);
                return;
            }
            var dest = target?.Full ?? current;
            if (!e.DataView.Contains(StandardDataFormats.StorageItems) || !CanSendInto(dest)) return;
            var deferral = e.GetDeferral();
            List<string> paths2;
            try { paths2 = (await e.DataView.GetStorageItemsAsync()).Select(i => i.Path).Where(s => !string.IsNullOrEmpty(s)).ToList(); }
            finally { deferral.Complete(); }
            await SendAsync(paths2, dest);
        }
    }
}
