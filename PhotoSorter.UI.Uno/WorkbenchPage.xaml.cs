using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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

    public WorkbenchPage(WorkbenchViewModel vm, IFolderSelection picker)
    {
        this.vm = vm; this.picker = picker;
        InitializeComponent();
        DataContext = vm;
        ModeBox.ItemsSource = Enum.GetValues<ImportMode>();
        MediaBox.ItemsSource = Enum.GetValues<MediaType>();
        PresetBox.ItemsSource = new[] { "%YYYY%/%MM%", "%YYYY%/%MMM%", "%YYYY%/%MM%/%dd%", "%YYYY%/%MM%%Comment%" };
        var s = vm.Settings;
        SourceBox.Text = s.Source; DestinationBox.Text = s.Destination; PatternBox.Text = s.Pattern;
        ModeBox.SelectedItem = s.Mode; MediaBox.SelectedItem = s.Media;
        FallbackBox.IsChecked = s.Fallback; PreviewBox.IsChecked = s.Preview;
        ApplyWidths();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Folders)) RebuildTree();
            if (e.PropertyName is nameof(vm.Progress) or nameof(vm.IsAnalyzing)) UpdateProgress();
        };
        initialized = true;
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
                await vm.AnalyzeAsync();
                await Task.Delay(3000);
                var realized = Enumerable.Range(0, FileList.Items.Count).Count(i => FileList.ContainerFromIndex(i) != null);
                if (FileList.Items.Count > 0) FileList.ScrollIntoView(FileList.Items[^1]);
                await Task.Delay(1000);
                var lastRealized = FileList.Items.Count > 0 && FileList.ContainerFromIndex(FileList.Items.Count - 1) != null;
                File.WriteAllText(virtualizationMarker, $"{FileList.Items.Count} {realized} {vm.State} {lastRealized}");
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

    private void ConfigurationChanged(object sender, RoutedEventArgs e)
    {
        if (!initialized) return;
        vm.Update(vm.Settings with
        {
            Source = SourceBox.Text, Destination = DestinationBox.Text, Pattern = PatternBox.Text,
            Mode = ModeBox.SelectedItem is ImportMode m ? m : ImportMode.Copy,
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
            if (await picker.PickAsync() is { Length: > 0 } path) box.Text = path;
            vm.RefreshValidation();
        }
        catch (Exception ex) { PickerError.Text = ex.Message; }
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
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
            vm.Update(vm.Settings with { Culture = culture.Text, Sidecars = sidecars.Text });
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
    private void FileSelected(object sender, SelectionChangedEventArgs e) => vm.Selected = FileList.SelectedItem as FileRow;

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
        ConfigurationPanel.Width = Math.Max(620, e.NewSize.Width - 24);
        Workspace.Width = Math.Max(650, e.NewSize.Width - 24);
        WorkspaceScroll.HorizontalScrollBarVisibility = e.NewSize.Width - 24 < 650 ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
    }

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Workspace.Height = e.NewSize.Height;
    }

    private void ApplyWidths()
    {
        var left = Math.Clamp(vm.Settings.LeftWidth, .15, .35);
        var right = Math.Clamp(vm.Settings.RightWidth, .2, .4);
        LeftColumn.Width = new GridLength(left, GridUnitType.Star);
        RightColumn.Width = new GridLength(right, GridUnitType.Star);
        CenterColumn.Width = new GridLength(1-left-right, GridUnitType.Star);
    }
    private void LeftDragged(object sender, DragDeltaEventArgs e)
    {
        vm.Update(vm.Settings with { LeftWidth = Math.Clamp(vm.Settings.LeftWidth + e.HorizontalChange / Math.Max(1, Workspace.ActualWidth), .15, .35) });
        ApplyWidths();
    }
    private void RightDragged(object sender, DragDeltaEventArgs e)
    {
        vm.Update(vm.Settings with { RightWidth = Math.Clamp(vm.Settings.RightWidth - e.HorizontalChange / Math.Max(1, Workspace.ActualWidth), .2, .4) });
        ApplyWidths();
    }
}
