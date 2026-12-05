using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static Twindro.L;

namespace Twindro;

// Phone files, part 4: building the command bar, the address row, the status bar and the transfer strip.
public sealed partial class MainWindow
{
    sealed partial class FilesCtl
    {
        // ---- command bar

        AppBarButton Btn(string glyph, string label, string? keys, Func<Task> click)
        {
            var b = new AppBarButton { Icon = new FontIcon { Glyph = glyph }, Label = label };
            if (keys != null) b.KeyboardAcceleratorTextOverride = keys;
            ToolTipService.SetToolTip(b, keys == null ? label : label + " (" + keys + ")");
            b.Click += async (_, _) => await click();
            return b;
        }

        void BuildCommandBar()
        {
            cmd = new CommandBar
            {
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
                IsDynamicOverflowEnabled = true,
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            btnNew = Btn("", T("files.newfolder"), "Ctrl+Shift+N", NewFolderAsync);
            btnCut = Btn("", T("files.cut"), "Ctrl+X", () => CopyToClipboard(cut: true));
            btnCopy = Btn("", T("files.copy"), "Ctrl+C", () => CopyToClipboard(cut: false));
            btnPaste = Btn("", T("files.paste"), "Ctrl+V", () => PasteAsync());
            btnRename = Btn("", T("files.rename"), "F2", RenameAsync);
            btnDelete = Btn("", T("files.delete"), "Del", DeleteAsync);
            btnPull = Btn("", T("files.pull"), null, () => PullPickedAsync());
            btnSend = Btn("", T("files.send"), null, SendPickedAsync);
            btnSelect = new AppBarToggleButton { Icon = new FontIcon { Glyph = "" }, Label = T("files.select") };
            ToolTipService.SetToolTip(btnSelect, T("files.select"));
            btnSelect.Click += (_, _) => SetCheckMode(btnSelect.IsChecked == true);
            btnSort = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = T("files.sort") };
            btnView = new AppBarButton { Icon = new FontIcon { Glyph = "" }, Label = T("files.view") };
            btnSort.Flyout = SortFlyout();
            btnView.Flyout = ViewFlyout();
            btnPane = new AppBarToggleButton { Icon = new FontIcon { Glyph = "", MirroredWhenRightToLeft = true }, Label = T("files.pane") };
            ToolTipService.SetToolTip(btnPane, T("files.pane"));
            btnPane.Click += (_, _) => SetPane(btnPane.IsChecked == true);
            btnHidden = new AppBarToggleButton { Icon = new FontIcon { Glyph = "" }, Label = T("files.hidden"), IsChecked = w._filesHidden };
            btnHidden.Click += (_, _) => SetHidden(btnHidden.IsChecked == true);
            var refresh = Btn("", T("files.refresh"), "F5", RefreshAsync);

            foreach (var c in new ICommandBarElement[]
                     { btnNew, new AppBarSeparator(), btnCut, btnCopy, btnPaste, btnRename, btnDelete, new AppBarSeparator(), btnPull, btnSend,
                       new AppBarSeparator(), btnSelect, new AppBarSeparator(), btnSort, btnView, btnPane })
                cmd.PrimaryCommands.Add(c);
            cmd.SecondaryCommands.Add(btnHidden);
            cmd.SecondaryCommands.Add(refresh);
        }

        // ---- address row

        UIElement BuildAddressRow()
        {
            Button Small(string glyph, string label, bool mirror = false)
            {
                var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14, MirroredWhenRightToLeft = mirror }, Padding = new Thickness(10, 6, 10, 6) };
                AutomationProperties.SetName(b, label);
                ToolTipService.SetToolTip(b, label);
                return b;
            }
            btnBack = Small("", T("files.back"), mirror: true);
            btnFwd = Small("", T("files.forward"), mirror: true);
            btnUp = Small("", T("files.up"));
            btnRefresh = Small("", T("files.refresh"));
            btnBack.Click += async (_, _) => await GoBackAsync();
            btnFwd.Click += async (_, _) => await GoForwardAsync();
            btnUp.Click += async (_, _) => { if (w.ParentOf(current) is { } parent) await LoadAsync(parent); };
            btnRefresh.Click += async (_, _) => await RefreshAsync();

            btnPlaces = new DropDownButton { Content = T("files.places"), Visibility = Visibility.Collapsed };
            var placesMenu = new MenuFlyout();
            placesMenu.Opening += (_, _) => FillPlacesMenu(placesMenu);
            btnPlaces.Flyout = placesMenu;

            bar = new BreadcrumbBar { FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(bar, T("files.bar"));
            bar.ItemClicked += async (_, e) =>
            {
                if (e.Index >= 0 && e.Index < crumbs.Count) await LoadAsync(crumbs[e.Index].Path);
            };
            var barBox = new Border
            {
                Style = St("Card"), Padding = new Thickness(10, 3, 10, 3), Child = bar, MinHeight = 32,
            };
            // BreadcrumbBar keeps items it hid while it was narrow; setting the items again makes it lay them out for the new width.
            barBox.SizeChanged += (_, e) =>
            {
                if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 1 || bar.ItemsSource is not { } items) return;
                bar.ItemsSource = null;
                bar.ItemsSource = items;
            };

            search = new AutoSuggestBox { Width = 240, QueryIcon = new FontIcon { Glyph = "" }, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(search, T("files.search.name"));
            search.TextChanged += (_, e) =>
            {
                if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
                query = search.Text;
                if (found != null) { found = null; searching = false; searchCts?.Cancel(); }
                Rebuild();
            };
            search.QuerySubmitted += async (_, e) => await SearchAsync(e.QueryText);

            var row = new Grid { ColumnSpacing = 6 };
            foreach (var width in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            var items = new FrameworkElement[] { btnPlaces, btnBack, btnFwd, btnUp, barBox, btnRefresh, search };
            for (int i = 0; i < items.Length; i++)
            {
                items[i].VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(items[i], i);
                row.Children.Add(items[i]);
            }
            return row;
        }

        // ---- status bar and transfer strip

        TextBlock statusLeft = null!, statusRight = null!;
        HyperlinkButton statusClear = null!;
        Border strip = null!;
        TextBlock stripText = null!;
        ProgressBar stripBar = null!;
        Button stripCancel = null!;

        UIElement BuildStatus()
        {
            var g = new Grid { Margin = new Thickness(2, 0, 2, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            statusLeft = Tx("", "Secondary");
            statusLeft.VerticalAlignment = VerticalAlignment.Center;
            statusLeft.TextWrapping = TextWrapping.NoWrap;
            statusClear = new HyperlinkButton { Content = T("files.clear"), Padding = new Thickness(4, 0, 4, 0), FontSize = 12, Visibility = Visibility.Collapsed };
            statusClear.Click += (_, _) => Cur.SelectedItems.Clear();
            left.Children.Add(statusLeft);
            left.Children.Add(statusClear);
            statusRight = Tx("", "Secondary");
            statusRight.VerticalAlignment = VerticalAlignment.Center;
            statusRight.TextWrapping = TextWrapping.NoWrap;
            statusRight.TextReadingOrder = TextReadingOrder.UseFlowDirection; // the text starts with a number: don't let it turn the line left-to-right in Arabic
            Grid.SetColumn(statusRight, 1);
            g.Children.Add(left);
            g.Children.Add(statusRight);
            return g;
        }

        UIElement BuildStrip()
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            stripText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextReadingOrder = TextReadingOrder.DetectFromContent };
            stripBar = new ProgressBar { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
            stripCancel = new Button { Content = T("cancel") };
            stripCancel.Click += (_, _) => { stripCancel.IsEnabled = false; w._filesJob?.Cts.Cancel(); };
            Grid.SetColumn(stripBar, 1);
            Grid.SetColumn(stripCancel, 2);
            g.Children.Add(stripText);
            g.Children.Add(stripBar);
            g.Children.Add(stripCancel);
            strip = new Border { Style = St("Card"), Padding = new Thickness(14, 8, 14, 8), Child = g, Visibility = Visibility.Collapsed };
            return strip;
        }

        void OnJobChanged()
        {
            if (!IsLive) return;
            var job = w._filesJob;
            strip.Visibility = job == null ? Visibility.Collapsed : Visibility.Visible;
            if (job != null)
            {
                var verb = T(job.Verb);
                stripText.Text = job.Total > 1
                    ? T("files.job.of").Replace("{0}", verb).Replace("{1}", Math.Min(job.Done + 1, job.Total).ToString()).Replace("{2}", job.Total.ToString()).Replace("{3}", job.Current)
                    : T("files.job.one").Replace("{0}", verb).Replace("{1}", job.Current);
                stripBar.IsIndeterminate = job.Fraction == null;
                if (job.Fraction is double f) stripBar.Value = Math.Clamp(f, 0, 1) * 100;
                stripCancel.IsEnabled = !job.Cts.IsCancellationRequested;
            }
            UpdateCommands();
        }
    }
}
