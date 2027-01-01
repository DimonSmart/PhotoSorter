using PhotoSorter.Workbench;
using PhotoSorterEngine;
using System.IO.Abstractions;
using Xunit;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorter.UI.Tests;

public sealed class WorkbenchTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "photosorter-ui-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private string Config => Path.Combine(root, "settings.json");
    private SettingsStore Store => new(Config);
    private WorkbenchSettings Settings => new() { Source = Source, Destination = Destination, Culture = "en-US" };
    private ImportPlanner Planner => new(new FileSystem(), new FileCreationDatetimeExtractor(new FileSystem()), new Renamer());

    public WorkbenchTests()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Destination);
    }

    private WorkbenchViewModel Create(Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan>? plan = null)
    {
        var vm = plan == null ? new WorkbenchViewModel(Planner, new Renamer(), Store) : new WorkbenchViewModel(plan, new Renamer(), Store);
        vm.Update(Settings);
        return vm;
    }

    private string AddMedia()
    {
        var path = Path.Combine(Source, "test.jpg");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Canon_40D.jpg"), path);
        return path;
    }

    [Fact] public void UI01_MissingSettings() => Assert.Equal(WorkbenchState.Initial, new WorkbenchViewModel(Planner, new Renamer(), Store).State);
    [Fact] public void UI02_PreviewDefault() => Assert.True(Store.Load().Preview);
    [Fact] public void UI03_OptionsMapping()
    {
        var options = (Settings with { Mode = ImportMode.Move, Media = MediaType.Video, Pattern = "%YYYY%", Sidecars = "xmp; .txt", Fallback = false }).ToOptions();
        Assert.Equal(ImportMode.Move, options.Mode); Assert.Equal(MediaType.Video, options.MediaType);
        Assert.Equal("%YYYY%", options.NamePattern); Assert.Equal("en-US", options.CultureName);
        Assert.False(options.UseFileCreationDateIfNoExif); Assert.Equal(new[] { ".txt", ".xmp" }, options.SidecarExtensions.ToArray());
        Assert.Equal(Source, options.SourceDirectory); Assert.Equal(Destination, options.DestinationDirectory);
    }
    [Fact] public void UI04_SameDirectoryAllowed()
    {
        var vm = Create(); vm.Update(Settings with { Destination = Source }); Assert.True(vm.CanAnalyze);
    }
    [Fact] public void UI05_InvalidPath()
    {
        var vm = Create(); vm.Update(Settings with { Source = Path.Combine(root, "missing") }); Assert.False(vm.CanAnalyze);
    }
    [Fact] public async Task UI06_RealPreview()
    {
        AddMedia(); var vm = Create(); await vm.AnalyzeAsync();
        Assert.Equal(WorkbenchState.Ready, vm.State); Assert.Single(vm.CurrentPlan!.Items);
    }
    [Fact] public async Task UI07_ReadOnlyAnalysis()
    {
        var path = AddMedia(); var before = File.ReadAllBytes(path);
        var vm = Create(); vm.Update(Settings with { Mode = ImportMode.Move }); await vm.AnalyzeAsync();
        Assert.Equal(before, File.ReadAllBytes(path)); Assert.Empty(Directory.GetFileSystemEntries(Destination));
    }
    [Fact] public async Task UI08_Invalidate()
    {
        AddMedia(); var vm = Create(); await vm.AnalyzeAsync(); vm.Update(Settings with { Fallback = false });
        Assert.Null(vm.CurrentPlan); Assert.Equal(WorkbenchState.Stale, vm.State); Assert.Empty(vm.Files);
    }
    [Fact] public async Task UI09_RejectStaleAsyncResult()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create((o,p,t) => { entered.SetResult(); release.Wait(t); return Planner.Plan(o,p,t); });
        var pending = vm.AnalyzeAsync();
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); vm.Update(Settings with { Mode = ImportMode.Move }); }
        finally { release.Set(); }
        await pending;
        Assert.Null(vm.CurrentPlan); Assert.Equal(WorkbenchState.Stale, vm.State);
    }
    [Fact] public async Task UI10_RejectParallel()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var vm = Create((o,p,t) => { Interlocked.Increment(ref calls); entered.TrySetResult(); release.Wait(t); return Planner.Plan(o,p,t); });
        var pending = vm.AnalyzeAsync();
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.False(vm.CanAnalyze); await vm.AnalyzeAsync(); }
        finally { release.Set(); }
        await pending; Assert.Equal(1, calls);
    }
    [Fact] public async Task UI11_Cancel()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create((o,p,t) => { entered.SetResult(); t.WaitHandle.WaitOne(); t.ThrowIfCancellationRequested(); return Planner.Plan(o,p,t); });
        var pending = vm.AnalyzeAsync();
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); } finally { vm.Cancel(); }
        await pending; Assert.Equal(WorkbenchState.Cancelled, vm.State); Assert.Null(vm.CurrentPlan);
    }
    [Fact] public async Task UI12_Error()
    {
        var vm = Create((o,p,t) => throw new IOException("test failure")); await vm.AnalyzeAsync();
        Assert.Equal(WorkbenchState.Failed, vm.State); Assert.Contains("test failure", vm.Message);
    }
    [Fact] public async Task UI13_Statistics()
    {
        AddMedia(); var vm = Create(); await vm.AnalyzeAsync();
        Assert.Contains("Discovered 1", vm.Summary); Assert.Contains("Copy 1", vm.Summary);
        Assert.Equal(1, vm.CurrentPlan!.Statistics[ImportAction.Copy]);
    }
    [Fact] public async Task UI14_FilterFolder()
    {
        AddMedia(); var vm = Create(); await vm.AnalyzeAsync(); var summary = vm.Summary;
        vm.Filter = PreviewFilter.Skipped; Assert.Empty(vm.Files); vm.Filter = PreviewFilter.All; vm.Folder = vm.Folders[0].Children[0];
        Assert.Single(vm.Files); Assert.Equal(summary, vm.Summary);
    }
    [Fact] public async Task UI15_Selection()
    {
        var path = AddMedia(); var vm = Create(); await vm.AnalyzeAsync(); vm.Selected = vm.Files[0];
        Assert.Contains(path, vm.Properties);
        Assert.Contains($"Timezone certainty: {vm.Selected!.Item.DateAnalysis!.Selected!.TimeZoneCertainty}", vm.Properties);
        vm.Selected = null; Assert.Equal("Select a file", vm.Properties);
    }
    [Fact] public async Task UI16_DateCandidates()
    {
        AddMedia(); var vm = Create(); await vm.AnalyzeAsync(); vm.Selected = vm.Files[0];
        var selected = vm.Selected.Item.DateAnalysis!.Selected!;
        Assert.Contains(selected.TagName, vm.Dates); Assert.Contains("SELECTED", vm.Dates);
        foreach (var candidate in vm.Selected.Item.DateAnalysis.Candidates) Assert.Contains(candidate.TagName, vm.Dates);
    }
    [Fact] public async Task UI17_Unassigned()
    {
        File.WriteAllText(Path.Combine(Source,"invalid.jpg"), "invalid"); var vm = Create();
        vm.Update(Settings with { Fallback = false }); await vm.AnalyzeAsync();
        vm.Folder = Assert.Single(vm.Folders[0].Children); Assert.Single(vm.Files); Assert.Null(vm.Files[0].Item.Destination);
    }
    [Fact] public void UI18_Restore()
    {
        var settings = Settings with { Preview = false, LeftWidth = .3, RightWidth = .25, Sidecars = "xmp", Mode = ImportMode.Move, WindowWidth = 1000 };
        Create().Update(settings); Assert.Equal(settings, Store.Load());
        var vm = new WorkbenchViewModel(Planner, new Renamer(), Store); Assert.Equal(WorkbenchState.PreviewDisabled, vm.State); Assert.Null(vm.CurrentPlan);
    }
    [Fact] public void WindowSizeFitsSmallerDisplayWithoutChangingSavedSettings()
    {
        var settings = Settings with { WindowWidth = 1200, WindowHeight = 800 };
        Assert.Equal((921, 691), settings.WindowSizeForDisplay(1024, 768));
        Assert.Equal((1200, 800), settings.WindowSizeForDisplay(1920, 1080));
        Assert.Equal((1200, 800), settings.WindowSizeForDisplay(0, 0));
        Assert.Equal(1200, settings.WindowWidth);
        Assert.Equal(800, settings.WindowHeight);
    }
    [Fact] public void UI19_CorruptSettings()
    {
        File.WriteAllText(Config, "{"); Assert.True(Store.Load().Preview);
    }
    [Fact] public async Task UI20_PreviewDisabledDoesNotExecute()
    {
        var path = AddMedia(); var vm = Create(); vm.Update(Settings with { Preview = false, Mode = ImportMode.Move });
        Assert.True(File.Exists(path)); await vm.AnalyzeAsync();
        Assert.True(File.Exists(path)); Assert.Empty(Directory.GetFileSystemEntries(Destination));
        Assert.Equal(WorkbenchState.PreviewDisabled, vm.State);
    }
    [Fact] public async Task EmptyPlanIsSuccessful()
    {
        var vm = Create(); await vm.AnalyzeAsync(); Assert.Equal(WorkbenchState.Empty, vm.State); Assert.Empty(vm.Files);
    }


    [Fact] public async Task DeepFolderTreeUsesPlanAndCounts()
    {
        AddMedia();
        File.Copy(Path.Combine(Source, "test.jpg"), Path.Combine(Source, "second.jpg"));
        var vm = Create(); vm.Update(Settings with { Pattern = "%YYYY%/%MM%/%dd%" });
        await vm.AnalyzeAsync();
        var all = vm.Folders[0];
        Assert.Equal(2, all.Count);
        var copy = Assert.Single(all.Children); Assert.Equal("To copy", copy.Label);
        var year = Assert.Single(copy.Children);
        var month = Assert.Single(year.Children);
        var day = Assert.Single(month.Children);
        Assert.Equal(2, day.Count);
        Assert.All(vm.CurrentPlan!.Items, i => Assert.Equal(day.Path, Path.GetDirectoryName(i.Destination)));
        vm.Folder = month;
        Assert.Equal(2, vm.Files.Count);
        Assert.Empty(Directory.GetFileSystemEntries(Destination));
    }

    [Fact] public async Task SearchFolderAndActionCombineWithoutChangingPlan()
    {
        AddMedia();
        File.Copy(Path.Combine(Source, "test.jpg"), Path.Combine(Source, "second.jpg"));
        var vm = Create(); await vm.AnalyzeAsync();
        var plan = vm.CurrentPlan;
        var first = vm.Files.Single(f => f.Name == "test.jpg");
        vm.Folder = vm.Folders[0].Children[0];
        vm.Filter = PreviewFilter.ToCopy; vm.Search = "TEST.JPG";
        Assert.Same(first, Assert.Single(vm.Files));
        Assert.Equal("1 / 2 files", vm.FileCount);
        vm.Filter = PreviewFilter.ToMove;
        Assert.Empty(vm.Files); Assert.Equal("No matching files.", vm.PreviewMessage);
        vm.Filter = PreviewFilter.ToCopy; Assert.Same(first, Assert.Single(vm.Files));
        Assert.Same(plan, vm.CurrentPlan);
    }

    [Fact] public async Task SortingAndViewSwitchRetainSelectionAndRowIdentity()
    {
        AddMedia();
        File.Copy(Path.Combine(Source, "test.jpg"), Path.Combine(Source, "alpha.jpg"));
        var vm = Create(); await vm.AnalyzeAsync();
        Assert.Equal(PreviewView.Grid, vm.View);
        var row = vm.Files[0]; Assert.Equal("alpha.jpg", row.Name);
        vm.Selected = row;
        vm.View = PreviewView.Table;
        vm.Sort = PreviewSort.Name; vm.Descending = true;
        Assert.Equal("test.jpg", vm.Files[0].Name);
        Assert.Same(row, vm.Files[1]); Assert.Same(row, vm.Selected);
        vm.View = PreviewView.Grid;
        Assert.Same(row, vm.Selected);
        vm.Search = "test"; Assert.Null(vm.Selected);
        Assert.Empty(vm.DateCandidates); Assert.Equal("Select a file", vm.Properties);
    }

    [Fact] public async Task DatesAndPropertiesComeFromEngineAndSurviveSelectionChanges()
    {
        AddMedia();
        File.Copy(Path.Combine(Source, "test.jpg"), Path.Combine(Source, "second.jpg"));
        var vm = Create(); await vm.AnalyzeAsync();
        foreach (var row in vm.Files)
        {
            vm.Selected = row;
            var analysis = row.Item.DateAnalysis!;
            Assert.Same(analysis.Candidates, vm.DateCandidates);
            var candidate = Assert.Single(vm.DateCandidates.Where(c => c.SelectionStatus == DateSelectionStatus.Selected));
            Assert.Equal(analysis.Selected, candidate);
            Assert.Equal(analysis.OrganizationDate, candidate.Date);
            Assert.Contains(candidate.Date!.Value.ToString("yyyy"), row.Destination);
            Assert.Contains(row.Item.Source, vm.Properties);
            Assert.NotEmpty(analysis.Properties);
            foreach (var property in analysis.Properties) Assert.Contains(property.Value, vm.Properties);
            Assert.All(vm.DateCandidates, c => Assert.False(string.IsNullOrWhiteSpace(DateReasonText.Describe(c.ReasonCode))));
        }
    }

    [Fact] public async Task DuplicateAndConflictFiltersUseActualPlan()
    {
        AddMedia();
        var vm = Create(); await vm.AnalyzeAsync();
        var target = vm.Files[0].Destination;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Source, "test.jpg"), target);
        await vm.AnalyzeAsync();
        vm.Filter = PreviewFilter.Duplicates;
        Assert.Equal(ImportAction.SkipIdentical, Assert.Single(vm.Files).Item.Action);
        vm.Filter = PreviewFilter.Skipped; Assert.Single(vm.Files);
        File.WriteAllText(target, "different");
        await vm.AnalyzeAsync();
        vm.Filter = PreviewFilter.Warnings;
        var row = Assert.Single(vm.Files);
        Assert.True(row.HasWarning); Assert.True(row.Item.NameConflictResolved);
        Assert.Equal(1, vm.Folders[0].Warnings);
        vm.Selected = row;
        Assert.Contains("conflict", vm.Properties, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RepeatImportShowsDisjointOutcomesAndExplicitReasons()
    {
        string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "Comparison", name);
        File.Copy(Fixture("original.jpg"), Path.Combine(Source, "IMG_1234.jpg"));
        File.Copy(Fixture("original.jpg"), Path.Combine(Source, "IMG_1235.jpg"));
        File.Copy(Fixture("original.jpg"), Path.Combine(Source, "IMG_1236.jpg"));
        File.Copy(Fixture("original.jpg"), Path.Combine(Destination, "IMG_1234_comment.jpg"));
        File.Copy(Fixture("orientation.jpg"), Path.Combine(Destination, "IMG_1235.jpg"));
        var vm = Create();
        vm.Update(Settings with { Pattern = "" });
        await vm.AnalyzeAsync();
        Assert.Equal(WorkbenchState.Ready, vm.State);
        var rootNode = Assert.Single(vm.Folders);
        Assert.Equal(3, rootNode.Count);
        Assert.Equal(3, rootNode.Children.Sum(c => c.Count));
        var copy = Assert.Single(rootNode.Children.Where(c => c.Label == "To copy"));
        Assert.Equal(1, copy.Count);
        var imported = Assert.Single(rootNode.Children.Where(c => c.Label == "Already imported"));
        Assert.Equal(2, imported.Count);
        Assert.Equal(2, imported.Children.Sum(c => c.Count));
        vm.Folder = Assert.Single(imported.Children.Where(c => c.Label == "Rotated images"));
        var row = Assert.Single(vm.Files);
        Assert.Equal(ImportAction.SkipVisualDuplicate, row.Item.Action);
        Assert.Contains("rotated", row.ReasonText, StringComparison.OrdinalIgnoreCase);
        vm.Selected = row;
        Assert.Contains("rotated", vm.Properties, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(row.MatchedPhoto);
        Assert.Equal(Path.Combine(Destination, "IMG_1235.jpg"), row.MatchedPhoto!.ImagePath);
        vm.Folder = copy;
        Assert.Equal("IMG_1236.jpg", Assert.Single(vm.Files).Name);
        vm.Folder = rootNode;
        vm.Filter = PreviewFilter.Duplicates;
        Assert.Equal(2, vm.Files.Count);
    }

    [Fact] public async Task ErrorRowsAndFolderCountsAreVisible()
    {
        AddMedia();
        var vm = Create(); await vm.AnalyzeAsync();
        var year = vm.Folders[0].Children[0].Children[0].Path!;
        File.WriteAllText(year, "blocks destination directory");
        await vm.AnalyzeAsync();
        vm.Filter = PreviewFilter.Errors;
        var row = Assert.Single(vm.Files);
        Assert.True(row.HasError); Assert.Equal(1, vm.Folders[0].Errors);
        vm.Selected = row; Assert.Contains("Error", vm.Properties);
    }

    [Fact] public async Task NewPlanRejectsPreviousSelection()
    {
        AddMedia();
        var vm = Create(); await vm.AnalyzeAsync(); var old = vm.Files[0]; vm.Selected = old;
        vm.Update(Settings with { Mode = ImportMode.Move });
        Assert.Equal(WorkbenchState.Stale, vm.State); Assert.Null(vm.Selected);
        Assert.Empty(vm.DateCandidates);
        await vm.AnalyzeAsync();
        vm.Selected = old;
        Assert.Null(vm.Selected); Assert.Equal("Select a file", vm.Properties);
        vm.Selected = vm.Files[0];
        Assert.Equal(ImportAction.Move, vm.Selected!.Item.Action);
    }

    [Fact] public async Task RootDestinationAndAllFilesAreDistinct()
    {
        AddMedia();
        var vm = Create(); vm.Update(Settings with { Pattern = "" });
        await vm.AnalyzeAsync();
        Assert.Equal(WorkbenchState.Ready, vm.State);
        var root = vm.Folders[0];
        var direct = Assert.Single(Assert.Single(root.Children).Children);
        Assert.Equal(".", direct.Label);
        vm.Folder = direct;
        Assert.Single(vm.Files);
        Assert.Equal("", vm.CurrentPlan!.DestinationFolderKeys[vm.Files[0].Item.Id]);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(300, 1)]
    [InlineData(350, 2)]
    [InlineData(800, 5)]
    public void GridColumnsAdaptToAvailableWidth(double width, int expected) =>
        Assert.Equal(expected, PreviewGridLayout.Columns(width));

    public void Dispose() => Directory.Delete(root, true);
    [Fact]
    public void LayoutWritesAreCoalescedAndFlushPersistsLastValue()
    {
        var vm = Create();
        var original = Store.Load();
        for (int i = 0; i < 50; i++) vm.Update(vm.Settings with { WindowWidth = 1000 + i });
        Assert.Equal(original, Store.Load());
        vm.FlushSettings();
        Assert.Equal(1049, Store.Load().WindowWidth);
    }

    [Fact]
    public async Task LargeFileListAppliesOnlyLatestFilterAndSort()
    {
        var fixture = AddMedia();
        for (int i = 0; i < 1000; i++) File.Copy(fixture, Path.Combine(Source, $"photo-{i:D4}.jpg"));
        var vm = Create();
        await vm.AnalyzeAsync();
        Assert.Equal(1001, vm.Files.Count);
        vm.Search = "photo-";
        vm.Search = "photo-009";
        vm.Sort = PreviewSort.Name;
        vm.Descending = true;
        await vm.WaitForFileRefreshAsync();
        Assert.Equal(10, vm.Files.Count);
        Assert.Equal("photo-0099.jpg", vm.Files[0].Name);
        vm.Search = "";
        vm.Update(vm.Settings with { Fallback = !vm.Settings.Fallback });
        await vm.WaitForFileRefreshAsync();
        Assert.Empty(vm.Files);
        Assert.Null(vm.CurrentPlan);
    }
}
