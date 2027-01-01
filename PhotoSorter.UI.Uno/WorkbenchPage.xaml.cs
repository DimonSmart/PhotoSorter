using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using PhotoSorter.Workbench;
using PhotoSorterEngine;
using System.Globalization;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorter.UI.Uno;

public sealed partial class WorkbenchPage : Page
{
    private readonly WorkbenchViewModel vm;
    private readonly IFolderSelection picker;
    private bool initialized;
    private bool syncingFiles;
    private GridCard[][] gridRows = [];
    private int gridColumns = 1;
    private long gridRevision;
    private Task gridRefresh = Task.CompletedTask;
    private Dictionary<int, GridCard> gridCards = new();
    private GridCard? selectedCard;
    private CancellationTokenSource? viewerLoad;
    private bool fitImage = true;
    private double zoom = 1;
    private static readonly string[] FilterLabels = ["All", "To Copy", "To Move", "Already in Place", "Duplicates", "Skipped", "Warnings", "Errors"];
    private static readonly string[] SortLabels = ["File name", "Date", "Date source", "Destination", "Action", "Status", "Size"];

    public WorkbenchPage(WorkbenchViewModel vm, IFolderSelection picker)
    {
        this.vm = vm; this.picker = picker;
        InitializeComponent();
        DataContext = vm;
        MediaBox.ItemsSource = Enum.GetValues<MediaType>();
        PresetBox.ItemsSource = new[] { "%YYYY%/%MM%", "%YYYY%/%MMM%", "%YYYY%/%MM%/%dd%", "%YYYY%/%MM%%Comment%" };
        var s = vm.Settings;
        SourceBox.Text = s.Source; DestinationBox.Text = s.Destination; PatternBox.Text = s.Pattern;
        MoveSwitch.IsOn = s.Mode == ImportMode.Move;
        MediaBox.SelectedItem = s.Media;
        FallbackBox.IsChecked = s.Fallback; PreviewBox.IsChecked = s.Preview;
        FilterBox.ItemsSource = FilterLabels; FilterBox.SelectedIndex = (int)vm.Filter;
        SortBox.ItemsSource = SortLabels; SortBox.SelectedIndex = (int)vm.Sort;
        ApplyWidths();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Folders)) { RebuildTree(); UpdateShortcuts(); }
            if (e.PropertyName is nameof(vm.Files) or nameof(vm.View)) SyncFiles();
            if (e.PropertyName == nameof(vm.Selected)) { SyncSelection(); UpdateDetails(); ApplyWidths(); if (ViewerOverlay.Visibility == Visibility.Visible) UpdateViewer(); }
            if (e.PropertyName == nameof(vm.PreviewMessage)) UpdateNotice();
            if (e.PropertyName is nameof(vm.Progress) or nameof(vm.IsAnalyzing)) UpdateProgress();
            if (e.PropertyName is nameof(vm.IsShowingResults) or nameof(vm.State)) UpdateResultMode();
        };
        initialized = true;
        SyncFiles(); UpdateDetails(); UpdateNotice(); UpdateResultMode();
        Loaded += WorkbenchLoaded;
    }

    private void WorkbenchLoaded(object sender, RoutedEventArgs args)
    {
        vm.RefreshValidation();
        Loaded -= WorkbenchLoaded;
        var marker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_MARKER");
        if (string.IsNullOrEmpty(marker)) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            File.WriteAllText(marker, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            var themeMarker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_THEME_MARKER");
            if (!string.IsNullOrEmpty(themeMarker)) File.WriteAllText(themeMarker, ActualTheme.ToString());
            var layoutMarker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_LAYOUT_MARKER");
            if (!string.IsNullOrEmpty(layoutMarker))
            {
                await Task.Delay(4000);
                File.WriteAllText(layoutMarker, FormattableString.Invariant($"page={ActualWidth}x{ActualHeight} xamlRoot={XamlRoot?.Size.Width}x{XamlRoot?.Size.Height} workspace={Workspace.ActualWidth}x{Workspace.ActualHeight} configuration={ConfigurationPanel.ActualWidth}"));
            }
            var virtualizationMarker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_VIRTUALIZATION_MARKER");
            if (!string.IsNullOrEmpty(virtualizationMarker))
            {
                var expectedCount = int.TryParse(Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_COLLECTION_SIZE"), out var size) ? size : 500;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var heartbeat = 0;
                var timer = DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(50);
                timer.Tick += (_, _) => heartbeat++;
                timer.Start();
                await vm.AnalyzeAsync();
                await gridRefresh;
                var planningMs = clock.Elapsed.TotalMilliseconds;
                timer.Stop();
                if (expectedCount >= 1000 && heartbeat < 1)
                    throw new InvalidOperationException("UI dispatcher did not run during large collection analysis.");
                await Task.Delay(2500);
                var gridRealized = Enumerable.Range(0, GridFiles.Items.Count)
                    .Where(i => GridFiles.ContainerFromIndex(i) != null).Sum(i => ((GridCard[])GridFiles.Items[i]).Length);
                if (gridRows.Sum(r => r.Length) != expectedCount || gridRealized < 1 || gridRealized >= 100)
                    throw new InvalidOperationException($"Grid virtualization failed: {gridRows.Sum(r => r.Length)} / {gridRealized}");
                var first = vm.Files[0];
                vm.Selected = first;
                if (!gridRows[0][0].IsSelected || DateCards.Children.Count < 2)
                    throw new InvalidOperationException("Grid selection did not update date details.");
                vm.View = PreviewView.Table;
                await Task.Delay(2500);
                if (!ReferenceEquals(FileList.SelectedItem, first) || !ReferenceEquals(vm.Selected, first))
                    throw new InvalidOperationException("Table view did not preserve selection.");
                clock.Restart();
                using (var thumbnailTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    if (await PreviewImages.LoadAsync(first, 256, thumbnailTimeout.Token) is not { PixelWidth: > 0, PixelHeight: > 0 })
                        throw new InvalidOperationException("Real photo thumbnail decoding failed.");
                }
                var thumbnailMs = clock.Elapsed.TotalMilliseconds;
                ViewerOverlay.Visibility = Visibility.Visible;
                UpdateViewer();
                for (int attempt = 0; attempt < 100 && ViewerImage.Source is null; attempt++) await Task.Delay(100);
                if (ViewerImage.Source is not BitmapImage { PixelWidth: > 0 })
                    throw new InvalidOperationException("Full-size image loading failed.");
                fitImage = false; zoom = 1; ApplyZoom();
                if (ZoomLabel.Text != "100%" && ZoomLabel.Text != "100 %")
                    throw new InvalidOperationException("Actual-size zoom failed.");
                Navigate(1);
                if (!ReferenceEquals(vm.Selected, vm.Files[1])) throw new InvalidOperationException("Next photo failed.");
                CloseViewer();
                vm.Selected = first;
                clock.Restart();
                vm.Search = first.Name;
                await vm.WaitForFileRefreshAsync();
                var filterMs = clock.Elapsed.TotalMilliseconds;
                if (!vm.Files.Contains(first)) throw new InvalidOperationException("Search removed matching selection.");
                vm.Search = "";
                await vm.WaitForFileRefreshAsync();
                clock.Restart();
                vm.Descending = true;
                await vm.WaitForFileRefreshAsync();
                vm.Descending = false;
                await vm.WaitForFileRefreshAsync();
                var sortMs = clock.Elapsed.TotalMilliseconds / 2;
                clock.Restart();
                vm.Folder = vm.Folders[0].Children[0];
                await vm.WaitForFileRefreshAsync();
                vm.Folder = vm.Folders[0];
                await vm.WaitForFileRefreshAsync();
                var folderMs = clock.Elapsed.TotalMilliseconds / 2;
                await Task.Delay(1000);
                var realized = Enumerable.Range(0, FileList.Items.Count).Count(i => FileList.ContainerFromIndex(i) != null);
                if (FileList.Items.Count > 0) FileList.ScrollIntoView(FileList.Items[^1]);
                await Task.Delay(1000);
                var lastRealized = FileList.Items.Count > 0 && FileList.ContainerFromIndex(FileList.Items.Count - 1) != null;
                var tableCount = FileList.Items.Count;
                clock.Restart();
                vm.View = PreviewView.Grid;
                await gridRefresh;
                var gridMs = clock.Elapsed.TotalMilliseconds;
                vm.Selected = first;
                if (gridRows.Length > 0) GridFiles.ScrollIntoView(gridRows[0]);
                DetailsPivot.SelectedIndex = 1;
                await Task.Delay(1000);
                File.WriteAllText(virtualizationMarker + ".metrics", FormattableString.Invariant(
                    $"UI BENCHMARK files={expectedCount} planning_ms={planningMs:F1} filter_ms={filterMs:F1} sort_ms={sortMs:F1} folder_ms={folderMs:F1} thumbnail_ms={thumbnailMs:F1} grid_ms={gridMs:F1} heartbeat={heartbeat} working_set_bytes={Environment.WorkingSet}"));
                File.WriteAllText(virtualizationMarker, $"{tableCount} {realized} {vm.State} {lastRealized} {gridRealized}");
                try { await SmokeImportAsync(virtualizationMarker + ".import"); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    File.WriteAllText(virtualizationMarker + ".import", "ERROR: " + ex);
                }
            }
            var pickerMarker = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_PICKER_MARKER");
            if (!string.IsNullOrEmpty(pickerMarker))
            {
                await Browse(SourceBox);
                File.WriteAllText(pickerMarker + ".source", string.IsNullOrEmpty(PickerError.Text) ? SourceBox.Text : "ERROR: " + PickerError.Text);
                await Browse(DestinationBox);
                File.WriteAllText(pickerMarker + ".destination", string.IsNullOrEmpty(PickerError.Text) ? DestinationBox.Text : "ERROR: " + PickerError.Text);
                await Browse(SourceBox);
                File.WriteAllText(pickerMarker, string.IsNullOrEmpty(PickerError.Text) ? SourceBox.Text : "ERROR: " + PickerError.Text);
            }
        });
    }

    private async Task SmokeImportAsync(string marker)
    {
        void Trace(string message) => File.AppendAllText(marker + ".trace", message + Environment.NewLine);
        Trace("Starting import smoke");
        var root = Path.GetDirectoryName(marker)!;
        var fixture = vm.CurrentPlan!.Items[0].Source;
        var source = Path.Combine(root, "import-source");
        var copyDestination = Path.Combine(root, "import-copy");
        var moveDestination = Path.Combine(root, "import-move");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(copyDestination);
        Directory.CreateDirectory(moveDestination);
        var photo = Path.Combine(source, "photo.jpg");
        File.Copy(fixture, photo);
        SourceBox.Text = source;
        DestinationBox.Text = copyDestination;
        MoveSwitch.IsOn = false;
        PreviewBox.IsChecked = true;
        ConfigurationChanged(this, new RoutedEventArgs());
        Trace($"Copy settings: {vm.Settings.Source} -> {vm.Settings.Destination}; {vm.Settings.Mode}");
        await vm.AnalyzeAsync();
        await Task.Delay(150);
        Trace($"Copy analyzed: {vm.State}, {vm.CurrentPlan?.Items.Length}, CanExecute={vm.CanExecute}, button={ExecuteButton.IsEnabled}; {vm.Message}");
        if (!ExecuteButton.IsEnabled || vm.CurrentPlan == null)
            throw new InvalidOperationException("Preview execution button unavailable.");
        var copyPlan = vm.CurrentPlan;
        EditImport(this, new RoutedEventArgs());
        if (Setup.Visibility != Visibility.Visible || Resume.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Cannot edit and resume preview.");
        ResumeReview(this, new RoutedEventArgs());
        if (Review.Visibility != Visibility.Visible || vm.CurrentPlan != copyPlan)
            throw new InvalidOperationException("Preview lost on return.");
        Trace("Executing Copy");
        await vm.ExecuteCommand.ExecuteAsync(null);
        await Task.Delay(150);
        Trace($"Copy executed: {vm.State}, {vm.Summary}, {vm.Message}");
        var copy = vm.LastResult?.Items.Single();
        if (copy?.Status != ImportStatus.Copied || !File.Exists(photo) || !File.Exists(copy.Destination) ||
            vm.LastResult!.PlanId != copyPlan.Id || ExecuteButton.IsEnabled || FolderHeader.Text != "Result categories")
            throw new InvalidOperationException("Uno Copy result mismatch.");
        vm.NextImport();
        DestinationBox.Text = moveDestination;
        MoveSwitch.IsOn = true;
        Trace($"Move settings: {vm.Settings.Source} -> {vm.Settings.Destination}; {vm.Settings.Mode}");
        await vm.AnalyzeAsync();
        await Task.Delay(150);
        Trace($"Move analyzed: {vm.State}, {vm.CurrentPlan?.Items.Length}; {vm.Message}");
        await vm.ExecuteCommand.ExecuteAsync(null);
        await Task.Delay(150);
        Trace($"Move executed: {vm.State}, {vm.Summary}, {vm.Message}");
        var move = vm.LastResult?.Items.Single();
        if (move?.Status != ImportStatus.Moved || File.Exists(photo) || !File.Exists(move.Destination))
            throw new InvalidOperationException("Uno Move result mismatch.");
        vm.Selected = vm.Files.Single();
        if (!DetailsAction.Text.Contains("Moved") || !vm.Properties.Contains(move.Destination!))
            throw new InvalidOperationException("Uno result details did not update.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (await PreviewImages.LoadAsync(vm.Selected!, 256, timeout.Token) is not { PixelWidth: > 0 })
            throw new InvalidOperationException("Moved photo could not be decoded at its destination.");
        var videoFixture = Environment.GetEnvironmentVariable("PHOTOSORTER_SMOKE_VIDEO");
        if (!string.IsNullOrEmpty(videoFixture))
        {
            vm.NextImport();
            File.Copy(videoFixture, Path.Combine(source, "video.mp4"));
            DestinationBox.Text = copyDestination;
            MoveSwitch.IsOn = false;
            ConfigurationChanged(this, new RoutedEventArgs());
            await vm.AnalyzeAsync();
            var video = vm.Files.Single();
            if (!video.Item.DateAnalysis!.Candidates.Any(c => c.Source == MediaDateSource.FFmpeg && c.Date.HasValue))
                throw new InvalidOperationException("FFmpeg video metadata missing.");
            using var videoTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (await PreviewImages.LoadAsync(video, 256, videoTimeout.Token) is not { PixelWidth: > 0, PixelHeight: > 0 })
                throw new InvalidOperationException("FFmpeg video thumbnail failed.");
        }
        File.WriteAllText(marker, "Copy Move Results OK");
    }

    private void ConfigurationChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized || !vm.CanEditConfiguration) return;
        vm.Update(vm.Settings with
        {
            Source = SourceBox.Text, Destination = DestinationBox.Text, Pattern = PatternBox.Text,
            Mode = MoveSwitch.IsOn ? ImportMode.Move : ImportMode.Copy,
            Media = MediaBox.SelectedItem is MediaType t ? t : MediaType.All,
            Fallback = FallbackBox.IsChecked == true, Preview = PreviewBox.IsChecked == true
        });
    }

    private void PresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && PresetBox.SelectedItem is string pattern)
        {
            PatternBox.Text = pattern; PresetBox.SelectedIndex = -1;
        }
    }

    private async void BrowseSource(object sender, RoutedEventArgs e) => await Browse(SourceBox);
    private async void BrowseDestination(object sender, RoutedEventArgs e) => await Browse(DestinationBox);
    private async Task Browse(TextBox box)
    {
        try
        {
            PickerError.Text = "";
            if (await picker.PickAsync() is { Length: > 0 } path && vm.CanEditConfiguration) box.Text = path;
            vm.RefreshValidation();
        }
        catch (Exception ex) { PickerError.Text = ex.Message; }
    }

    private async void OpenAbout(object sender, RoutedEventArgs e)
    {
        var version = typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "Unknown";
        var dialog = new ContentDialog
        {
            Title = "About PhotoSorter",
            Content = $"PhotoSorter {version}\nOrganize photos and videos by capture date.\nPreview Workbench · Uno Platform\nhttps://github.com/DimonSmart/PhotoSorter",
            CloseButtonText = "Close",
            XamlRoot = XamlRoot
        };
        await dialog.ShowAsync();
    }

    private async void OpenSettings(object sender, RoutedEventArgs e)
    {
        var culture = new TextBox { Header = "Culture (e.g. en-US)", Text = vm.Settings.Culture };
        var sidecars = new TextBox { Header = "Sidecar extensions", Text = vm.Settings.Sidecars };
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(culture); body.Children.Add(sidecars);
        body.Children.Add(new TextBlock { Text = "Move may delete matching source sidecars. Copy does not delete them.", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = "Markers: %YYYY%, %MM%, %MMM%, %MMM_ENG%, %MMMM%, %MMMM_ENG%, %MMMM_ENG_LOWER%, %d%, %dd%, %Comment% (existing folder comment).", TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog { Title = "Import settings", Content = body, PrimaryButtonText = "Save", CloseButtonText = "Cancel", XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && vm.CanEditConfiguration)
            vm.Update(vm.Settings with { Culture = culture.Text, Sidecars = sidecars.Text });
    }

    private void EditImport(object sender, RoutedEventArgs e) => ShowReview(false);
    private void ResumeReview(object sender, RoutedEventArgs e) => ShowReview(true);

    private void ShowReview(bool visible)
    {
        Setup.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        Review.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateShortcuts()
    {
        Shortcuts.Children.Clear();
        if (vm.CurrentPlan == null) return;
        foreach (var filter in new[] { PreviewFilter.Warnings, PreviewFilter.Errors })
        {
            var count = vm.FilterCount(filter);
            if (count == 0) continue;
            var button = new Button { Content = $"{filter} ({count})", HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                SearchBox.Text = "";
                vm.Folder = vm.Folders[0];
                FolderTree.SelectedNode = FolderTree.RootNodes.FirstOrDefault();
                FilterBox.SelectedIndex = (int)filter;
            };
            Shortcuts.Children.Add(button);
        }
    }

    private async void ShowDiagnostics(object sender, RoutedEventArgs e)
    {
        var diagnostics = vm.LastResult?.Diagnostics ?? vm.CurrentPlan?.Diagnostics ?? [];
        var lines = diagnostics.GroupBy(d => (d.IsError, d.Code, d.Message))
            .OrderByDescending(g => g.Key.IsError).ThenByDescending(g => g.Count())
            .Select(g => $"{g.Count()} × {(g.Key.IsError ? "Error" : "Warning")} ({g.Key.Code})  {g.Key.Message}");
        var log = Wrapped(string.Join("\n\n", lines));
        log.IsTextSelectionEnabled = true;
        await new ContentDialog { XamlRoot = XamlRoot, Title = "Diagnostics", CloseButtonText = "Close",
            Content = new ScrollViewer { Content = log, MaxHeight = 420 } }.ShowAsync();
    }

    private void UpdateResultMode()
    {
        var settings = vm.Settings;
        if (vm.State is WorkbenchState.Analyzing or WorkbenchState.DirectPlanning or WorkbenchState.Executing or WorkbenchState.Results)
            ShowReview(true);
        else if (vm.State is WorkbenchState.Initial or WorkbenchState.PreviewDisabled)
            ShowReview(false);
        Resume.Visibility = vm.CurrentPlan != null || vm.IsShowingResults ? Visibility.Visible : Visibility.Collapsed;
        Resume.Content = vm.IsShowingResults ? "Return to results" : "Return to preview";
        Analyze.Visibility = settings.Preview ? Visibility.Visible : Visibility.Collapsed;
        Direct.Visibility = settings.Preview ? Visibility.Collapsed : Visibility.Visible;
        ExecuteButton.Visibility = vm.IsShowingResults || !settings.Preview ? Visibility.Collapsed : Visibility.Visible;
        ExecuteButton.Content = Direct.Content = vm.ExecutionLabel;
        EditButton.IsEnabled = !vm.IsAnalyzing;
        EditButton.Visibility = vm.IsShowingResults ? Visibility.Collapsed : Visibility.Visible;
        if (!vm.IsShowingResults)
            Route.Text = $"{settings.Source}  →  {settings.Destination}     ·     {settings.Mode}   ·   {settings.Media}";
        var diagnostics = vm.LastResult?.Diagnostics ?? vm.CurrentPlan?.Diagnostics ?? [];
        LogButton.Visibility = diagnostics.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        LogButton.Content = $"Diagnostics · {diagnostics.Count(d => d.IsError)} errors · {diagnostics.Count(d => !d.IsError)} warnings";
        FolderHeader.Text = vm.IsShowingResults ? "Result categories" : "Import outcomes";
        FilterBox.Visibility = vm.IsShowingResults ? Visibility.Collapsed : Visibility.Visible;
        NextImportButton.Visibility = vm.IsShowingResults ? Visibility.Visible : Visibility.Collapsed;
        CloseResultsButton.Visibility = NextImportButton.Visibility;
    }

    private void CopyDetails(object sender, RoutedEventArgs e)
    {
        var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
        data.SetText(vm.Status + "\n" + vm.Summary + (vm.Selected == null ? "" : "\n\n" + vm.Properties));
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
    }

    private void RebuildTree()
    {
        FolderTree.RootNodes.Clear();
        foreach (var node in vm.Folders)
            FolderTree.RootNodes.Add(BuildNode(node, true));
    }

    private static TreeViewNode BuildNode(FolderNode node, bool expanded)
    {
        var result = new TreeViewNode { Content = node, IsExpanded = expanded };
        nodes.Add(result, node);
        foreach (var child in node.Children) result.Children.Add(BuildNode(child, false));
        return result;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TreeViewNode, FolderNode> nodes = new();
    private void FolderInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is FolderNode folder) vm.Folder = folder;
        else if (args.InvokedItem is TreeViewNode treeNode && nodes.TryGetValue(treeNode, out var node)) vm.Folder = node;
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (initialized) vm.Search = SearchBox.Text; }
    private void FilterChanged(object sender, SelectionChangedEventArgs e) { if (initialized && FilterBox.SelectedIndex >= 0) vm.Filter = (PreviewFilter)FilterBox.SelectedIndex; }
    private void SortChanged(object sender, SelectionChangedEventArgs e) { if (initialized && SortBox.SelectedIndex >= 0) vm.Sort = (PreviewSort)SortBox.SelectedIndex; }
    private void ReverseSort(object sender, RoutedEventArgs e) => SetDescending(!vm.Descending);
    private void SetDescending(bool descending)
    {
        vm.Descending = descending;
        SortDirection.Content = descending ? "↓" : "↑";
    }
    private void ColumnSort(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<PreviewSort>(tag, out var sort))
        {
            if (vm.Sort == sort) SetDescending(!vm.Descending);
            else { vm.Sort = sort; SortBox.SelectedIndex = (int)sort; SetDescending(false); }
        }
    }
    private void ShowGrid(object sender, RoutedEventArgs e) => vm.View = PreviewView.Grid;
    private void ShowTable(object sender, RoutedEventArgs e) => vm.View = PreviewView.Table;
    private void SyncFiles()
    {
        if (!initialized) return;
        syncingFiles = true;
        try
        {
            bool grid = vm.View == PreviewView.Grid;
            TileSize.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
            GridFiles.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
            FileList.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
            GridButton.IsEnabled = !grid; TableButton.IsEnabled = grid;
            if (grid)
            {
                FileList.ItemsSource = null;
                RebuildGridRows();
            }
            else
            {
                gridRevision++; GridFiles.ItemsSource = null; gridRows = []; gridCards = new(); selectedCard = null;
                FileList.ItemsSource = vm.Files; FileList.SelectedItem = vm.Selected;
            }
        }
        finally { syncingFiles = false; }
        UpdateNotice();
        if (ViewerOverlay.Visibility == Visibility.Visible) UpdateViewerButtons();
    }
    private void SyncSelection()
    {
        if (syncingFiles) return;
        syncingFiles = true;
        try
        {
            if (vm.View == PreviewView.Grid)
            {
                if (selectedCard is not null) selectedCard.IsSelected = false;
                selectedCard = vm.Selected is { } row && gridCards.TryGetValue(row.Item.Id, out var card)
                    && ReferenceEquals(card.Row, row) ? card : null;
                if (selectedCard is not null) selectedCard.IsSelected = true;
            }
            else FileList.SelectedItem = vm.Selected;
        }
        finally { syncingFiles = false; }
    }
    private void FileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || syncingFiles || sender is not ListViewBase list) return;
        if (vm.View == PreviewView.Table && list == FileList)
            vm.Selected = list.SelectedItem as FileRow;
    }
    private void TileSizeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (initialized && vm.View == PreviewView.Grid) RebuildGridRows();
    }

    private void RebuildGridRows()
    {
        var size = TileSize.Value;
        gridColumns = PreviewGridLayout.Columns(GridFiles.ActualWidth, size);
        var columns = gridColumns;
        var source = vm.Files;
        var revision = ++gridRevision;
        if (source.Count >= 1000)
        {
            GridFiles.ItemsSource = null;
            gridRows = []; gridCards = new(); selectedCard = null;
        }
        gridRefresh = RebuildAsync();

        async Task RebuildAsync()
        {
            (GridCard[][] Rows, Dictionary<int, GridCard> Cards) Build()
            {
                var cards = source.Select(r => new GridCard(r, size)).ToArray();
                return (cards.Chunk(columns).ToArray(), cards.ToDictionary(c => c.Row.Item.Id));
            }
            var projection = source.Count >= 1000 ? await Task.Run(Build) : Build();
            if (revision != gridRevision || vm.View != PreviewView.Grid) return;
            gridRows = projection.Rows;
            gridCards = projection.Cards;
            selectedCard = vm.Selected is { } row && gridCards.TryGetValue(row.Item.Id, out var card)
                && ReferenceEquals(card.Row, row) ? card : null;
            if (selectedCard is not null) selectedCard.IsSelected = true;
            GridFiles.ItemsSource = gridRows;
        }
    }
    private void GridFilesSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (initialized && vm.View == PreviewView.Grid && PreviewGridLayout.Columns(e.NewSize.Width, TileSize.Value) != gridColumns)
            RebuildGridRows();
    }
    private void GridCardSelected(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GridCard card }) vm.Selected = card.Row;
    }
    private void GridCardDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GridCard card }) return;
        vm.Selected = card.Row;
        ShowViewerForSelection();
        e.Handled = true;
    }
    private void UpdateNotice() => PreviewNotice.Visibility = string.IsNullOrEmpty(vm.PreviewMessage) ? Visibility.Collapsed : Visibility.Visible;

    private void UpdateDetails()
    {
        // Preview the source and confirmed existing file side by side; both use
        // their own immutable snapshots so the thumbnail cache cannot mix them up.
        DetailsImage.Row = vm.Selected;
        var matched = vm.Selected?.MatchedPhoto;
        MatchedPhotoImage.Row = matched;
        MatchedPhotoPanel.Visibility = matched is null ? Visibility.Collapsed : Visibility.Visible;
        MatchedPhotoColumn.Width = matched is null ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        DetailsName.Text = vm.Selected?.Name ?? "Select a file";
        DetailsAction.Text = vm.Selected is { } row ? row.Action + " · " + row.Attention : "";
        DetailsReason.Text = vm.Selected is { } selectedRow ? selectedRow.ReasonText + (selectedRow.MatchText.Length > 0 ? "\n" + selectedRow.MatchText : "") : "";
        DetailsWarning.Text = vm.Selected?.WarningText ?? "";
        DetailsWarning.Visibility = string.IsNullOrEmpty(DetailsWarning.Text) ? Visibility.Collapsed : Visibility.Visible;
        DateCards.Children.Clear();
        DatesHeader.Text = vm.Selected == null ? "Dates" : $"Dates ({vm.DateCandidates.Count})";
        if (vm.Selected is null) { DateCards.Children.Add(Wrapped("Select a file")); return; }
        if (vm.DateCandidates.Count == 0) { DateCards.Children.Add(Wrapped("No date candidates.")); return; }
        DateCards.Children.Add(Wrapped("Automatic selection · Organization date: " + vm.Selected.Date));
        foreach (var date in vm.DateCandidates.OrderByDescending(c => c.SelectionStatus == DateSelectionStatus.Selected))
        {
            bool selected = date.SelectionStatus == DateSelectionStatus.Selected;
            var content = new StackPanel { Spacing = 3 };
            var title = Wrapped($"{date.Source} / {date.TagName}");
            title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            content.Children.Add(title);
            var status = Wrapped(selected ? "SELECTED" : date.SemanticKind == MediaDateKind.FileCreation &&
                date.ReasonCode == DateSelectionReason.HigherPriorityCandidateExists ? "Excluded · fallback not needed" : date.SelectionStatus.ToString());
            status.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            content.Children.Add(status);
            content.Children.Add(Wrapped($"{date.Date?.ToString("yyyy-MM-dd") ?? "Invalid date"} {date.Time?.ToString("HH:mm:ss.fffffff") ?? "Time unspecified"}"));
            content.Children.Add(Wrapped($"Offset: {FormatOffset(date.UtcOffset)} · {date.TimeZoneCertainty}"));
            content.Children.Add(Wrapped($"Meaning: {date.SemanticKind}"));
            content.Children.Add(Wrapped(DateReasonText.Describe(date.ReasonCode)));
            content.Children.Add(Wrapped("Raw: " + date.RawValue));
            DateCards.Children.Add(new Border
            {
                BorderThickness = new Thickness(selected ? 2 : 1), CornerRadius = new CornerRadius(4),
                BorderBrush = new SolidColorBrush(selected ? Microsoft.UI.Colors.DodgerBlue : Microsoft.UI.Colors.Gray),
                Padding = new Thickness(7), Child = content
            });
        }
    }

    private static TextBlock Wrapped(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private static string FormatOffset(TimeSpan? value) => value is not { } offset ? "Unspecified" :
        "UTC" + (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm");

    private void OpenPhoto(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender != DetailsImage)
        {
            var element = e.OriginalSource as DependencyObject;
            while (element is not null && element is not ListViewItem && element is not GridViewItem)
                element = VisualTreeHelper.GetParent(element);
            if (element is FrameworkElement { DataContext: FileRow row }) vm.Selected = row;
            else return;
        }
        ShowViewerForSelection();
        e.Handled = true;
    }
    private void ShowViewerForSelection()
    {
        if (vm.Selected is not { IsPhoto: true }) return;
        ViewerOverlay.Visibility = Visibility.Visible;
        CloseViewerButton.Focus(FocusState.Programmatic);
        UpdateViewer();
    }
    private async void UpdateViewer()
    {
        viewerLoad?.Cancel(); viewerLoad = null;
        ViewerImage.Source = null;
        if (vm.Selected is not { IsPhoto: true } row) { CloseViewer(); return; }
        ViewerName.Text = row.Name; ViewerMessage.Text = "Loading photo…";
        ViewerMessage.Visibility = Visibility.Visible;
        fitImage = true; zoom = 1;
        UpdateViewerButtons();
        using var cts = new CancellationTokenSource(); viewerLoad = cts;
        try
        {
            var bitmap = await PreviewImages.LoadAsync(row, 0, cts.Token);
            if (!ReferenceEquals(viewerLoad, cts) || cts.IsCancellationRequested) return;
            if (bitmap == null) { ViewerMessage.Text = "Photo unavailable"; return; }
            ViewerImage.Source = bitmap; ViewerMessage.Visibility = Visibility.Collapsed;
            ApplyZoom();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (ReferenceEquals(viewerLoad, cts)) ViewerMessage.Text = "Photo unavailable"; }
        finally { if (ReferenceEquals(viewerLoad, cts)) viewerLoad = null; }
    }
    private FileRow? Neighbor(int direction)
    {
        if (vm.Selected is null) return null;
        var photos = vm.Files.Where(r => r.IsPhoto).ToArray();
        int index = Array.IndexOf(photos, vm.Selected);
        int target = index + direction;
        return index >= 0 && target >= 0 && target < photos.Length ? photos[target] : null;
    }
    private void UpdateViewerButtons()
    {
        PreviousPhoto.IsEnabled = Neighbor(-1) != null;
        NextPhoto.IsEnabled = Neighbor(1) != null;
    }
    private void Navigate(int direction)
    {
        if (Neighbor(direction) is { } row)
        {
            vm.Selected = row;
            if (vm.View == PreviewView.Grid)
            {
                var group = gridRows.FirstOrDefault(g => g.Any(c => ReferenceEquals(c.Row, row)));
                if (group is not null) GridFiles.ScrollIntoView(group);
            }
            else FileList.ScrollIntoView(row);
        }
    }
    private void PreviousClicked(object sender, RoutedEventArgs e) => Navigate(-1);
    private void NextClicked(object sender, RoutedEventArgs e) => Navigate(1);
    private void CloseViewerClicked(object sender, RoutedEventArgs e) => CloseViewer();
    private void CloseViewer()
    {
        viewerLoad?.Cancel(); viewerLoad = null;
        ViewerOverlay.Visibility = Visibility.Collapsed;
        ViewerImage.Source = null;
        if (vm.View == PreviewView.Grid) GridFiles.Focus(FocusState.Programmatic);
        else FileList.Focus(FocusState.Programmatic);
    }
    private void ViewerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape) { CloseViewer(); e.Handled = true; }
        else if (e.Key == VirtualKey.Left) { Navigate(-1); e.Handled = true; }
        else if (e.Key == VirtualKey.Right) { Navigate(1); e.Handled = true; }
    }
    private void FitClicked(object sender, RoutedEventArgs e) { fitImage = true; ApplyZoom(); }
    private void ActualSizeClicked(object sender, RoutedEventArgs e) { fitImage = false; zoom = 1; ApplyZoom(); }
    private void ZoomOutClicked(object sender, RoutedEventArgs e) { fitImage = false; zoom = Math.Max(.05, zoom / 1.25); ApplyZoom(); }
    private void ZoomInClicked(object sender, RoutedEventArgs e) { fitImage = false; zoom = Math.Min(8, zoom * 1.25); ApplyZoom(); }
    private void ViewerSizeChanged(object sender, SizeChangedEventArgs e) { if (fitImage) ApplyZoom(); }
    private void ViewerImageOpened(object sender, RoutedEventArgs e) => ApplyZoom();
    private void ApplyZoom()
    {
        if (ViewerImage.Source is not BitmapImage { PixelWidth: > 0, PixelHeight: > 0 } bitmap) return;
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var width = bitmap.PixelWidth / scale;
        var height = bitmap.PixelHeight / scale;
        if (fitImage) zoom = Math.Max(.001, Math.Min(ViewerScroll.ActualWidth / width, ViewerScroll.ActualHeight / height));
        ViewerImage.Width = width * zoom; ViewerImage.Height = height * zoom;
        ZoomLabel.Text = $"{zoom:P0}" + (fitImage ? " (Fit)" : "");
    }

    private void UpdateProgress()
    {
        AnalysisProgress.Visibility = vm.IsAnalyzing ? Visibility.Visible : Visibility.Collapsed;
        var p = vm.Progress;
        AnalysisProgress.IsIndeterminate = p?.Total is not > 0;
        if (p?.Total is > 0) AnalysisProgress.Value = Math.Clamp(100d * p.Processed / p.Total.Value, 0, 100);
    }

    private void LayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!initialized) return;
        ConfigurationPanel.Width = Math.Clamp(e.NewSize.Width - 48, 560, 720);
        Workspace.Width = Math.Max(650, e.NewSize.Width - 24);
        WorkspaceScroll.HorizontalScrollBarVisibility = e.NewSize.Width - 24 < 650 ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
    }

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Workspace.Height = e.NewSize.Height;
    }

    private void PanelChanged(object sender, RoutedEventArgs e)
    {
        if (initialized) ApplyWidths();
    }

    private void ApplyWidths()
    {
        bool tree = TreeToggle.IsChecked == true;
        bool details = Inspector.SelectedIndex == 1 || Inspector.SelectedIndex == 0 && vm.Selected != null;
        NavigationPanel.Visibility = LeftGrip.Visibility = tree ? Visibility.Visible : Visibility.Collapsed;
        InspectorPanel.Visibility = RightGrip.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
        LeftColumn.MinWidth = tree ? 130 : 0;
        RightColumn.MinWidth = details ? 180 : 0;
        Workspace.ColumnDefinitions[1].Width = new GridLength(tree ? 8 : 0);
        Workspace.ColumnDefinitions[3].Width = new GridLength(details ? 8 : 0);
        var left = tree ? Math.Clamp(vm.Settings.LeftWidth, .12, .35) : 0;
        var right = details ? Math.Clamp(vm.Settings.RightWidth, .18, .4) : 0;
        LeftColumn.Width = new GridLength(left, GridUnitType.Star);
        RightColumn.Width = new GridLength(right, GridUnitType.Star);
        CenterColumn.Width = new GridLength(1-left-right, GridUnitType.Star);
    }
    private void LeftDragged(object sender, DragDeltaEventArgs e)
    {
        vm.Update(vm.Settings with { LeftWidth = Math.Clamp(vm.Settings.LeftWidth + e.HorizontalChange / Math.Max(1, Workspace.ActualWidth), .12, .35) });
        ApplyWidths();
    }
    private void RightDragged(object sender, DragDeltaEventArgs e)
    {
        vm.Update(vm.Settings with { RightWidth = Math.Clamp(vm.Settings.RightWidth - e.HorizontalChange / Math.Max(1, Workspace.ActualWidth), .18, .4) });
        ApplyWidths();
    }
}
