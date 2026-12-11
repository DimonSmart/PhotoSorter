using PhotoSorter.Workbench;
using PhotoSorterEngine;
using System.IO.Abstractions;
using Xunit;

namespace PhotoSorter.UI.Tests;

public sealed class ExecutionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "photosorter-ex-" + Guid.NewGuid().ToString("N"));
    private string Source => Path.Combine(root, "source");
    private string Destination => Path.Combine(root, "destination");
    private SettingsStore Store => new(Path.Combine(root, "settings.json"));
    private ImportPlanner Planner => new(new FileSystem(), new FileCreationDatetimeExtractor(new FileSystem()), new Renamer());
    private ImportExecutor Executor => new(new FileSystem());

    public ExecutionTests()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Destination);
    }

    private string Add(string name = "test.jpg")
    {
        var path = Path.Combine(Source, name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "TestData", "Canon_40D.jpg"), path);
        return path;
    }

    private WorkbenchViewModel Create(bool preview = true, ImportMode mode = ImportMode.Copy,
        Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan>? plan = null,
        Func<ImportPlan, IProgress<ImportProgress>, CancellationToken, ImportResult>? execute = null)
    {
        var vm = new WorkbenchViewModel(plan ?? Planner.Plan, new Renamer(), Store, execute ?? Executor.Execute);
        vm.Update(new() { Source = Source, Destination = Destination, Preview = preview, Mode = mode, Culture = "en-US" });
        return vm;
    }

    [Theory]
    [InlineData(true, ImportMode.Copy)]
    [InlineData(true, ImportMode.Move)]
    [InlineData(false, ImportMode.Copy)]
    [InlineData(false, ImportMode.Move)]
    public async Task EX01_to_EX04_RealImport(bool preview, ImportMode mode)
    {
        var source = Add();
        var bytes = File.ReadAllBytes(source);
        var vm = Create(preview, mode);
        Assert.Equal(!preview, vm.CanExecute);
        if (preview) await vm.AnalyzeAsync();
        var reviewed = vm.CurrentPlan;
        Assert.True(vm.CanExecute);
        await vm.ExecuteAsync();
        Assert.Equal(WorkbenchState.Results, vm.State);
        var result = Assert.Single(vm.LastResult!.Items);
        Assert.Equal(mode == ImportMode.Copy ? ImportStatus.Copied : ImportStatus.Moved, result.Status);
        Assert.Equal(mode == ImportMode.Copy, File.Exists(source));
        Assert.Equal(bytes, File.ReadAllBytes(result.Destination!));
        Assert.Null(vm.CurrentPlan);
        if (preview)
        {
            Assert.Equal(reviewed!.Id, vm.LastResult.PlanId);
            Assert.Equal(reviewed.Items[0].Destination, result.Destination);
            Assert.False(vm.CanExecute);
            await vm.ExecuteAsync();
            Assert.Equal(reviewed.Id, vm.LastResult.PlanId);
        }
        var row = Assert.Single(vm.Files);
        Assert.Equal(result.Destination, row.ImagePath);
        vm.Selected = row;
        Assert.Contains(result.Destination!, vm.Properties);
        Assert.Contains(result.Status.ToString(), vm.Properties);
    }

    [Fact]
    public async Task EX05_StalePlan()
    {
        Add();
        var vm = Create();
        await vm.AnalyzeAsync();
        vm.Update(vm.Settings with { Mode = ImportMode.Move });
        Assert.False(vm.CanExecute);
        await vm.ExecuteAsync();
        Assert.Null(vm.LastResult);
        Assert.Empty(Directory.GetFiles(Destination, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task EX07_EX14_ChangedTargetDoesNotBlockOtherFile()
    {
        var source = Add("a.jpg");
        Add("b.jpg");
        var vm = Create();
        await vm.AnalyzeAsync();
        var target = vm.CurrentPlan!.Items.Single(i => i.Source == source).Destination!;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "new target");
        await vm.ExecuteAsync();
        Assert.Equal("new target", File.ReadAllText(target));
        Assert.Contains(vm.LastResult!.Items, r => r.Status == ImportStatus.RequiresReplanning);
        Assert.Contains(vm.LastResult.Items, r => r.Status == ImportStatus.Copied);
    }

    [Theory]
    [InlineData(ImportMode.Copy, ImportStatus.SkippedIdentical)]
    [InlineData(ImportMode.Move, ImportStatus.DuplicateRemoved)]
    public async Task EX08_Identical(ImportMode mode, ImportStatus expected)
    {
        var source = Add();
        var vm = Create(mode: mode);
        await vm.AnalyzeAsync();
        var target = vm.CurrentPlan!.Items[0].Destination!;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
        await vm.AnalyzeAsync();
        await vm.ExecuteAsync();
        Assert.Equal(expected, Assert.Single(vm.LastResult!.Items).Status);
        Assert.Equal(mode == ImportMode.Copy, File.Exists(source));
    }

    [Fact]
    public async Task EX09_ConflictUsesReviewedDestination()
    {
        Add();
        var vm = Create();
        await vm.AnalyzeAsync();
        var target = vm.CurrentPlan!.Items[0].Destination!;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "different");
        await vm.AnalyzeAsync();
        var reviewed = vm.CurrentPlan!.Items[0].Destination;
        Assert.NotEqual(target, reviewed);
        await vm.ExecuteAsync();
        Assert.Equal(reviewed, Assert.Single(vm.LastResult!.Items).Destination);
        Assert.Equal("different", File.ReadAllText(target));
    }

    [Fact]
    public async Task EX10_Sidecars()
    {
        var source = Add();
        var sidecar = Path.ChangeExtension(source, ".xmp");
        File.WriteAllText(sidecar, "metadata");
        var vm = Create(mode: ImportMode.Move);
        vm.Update(vm.Settings with { Sidecars = "xmp" });
        await vm.AnalyzeAsync();
        await vm.ExecuteAsync();
        var result = Assert.Single(vm.LastResult!.Items);
        Assert.Equal(ImportStatus.Moved, result.Status);
        Assert.True(Assert.Single(result.Sidecars).Deleted);
        Assert.False(File.Exists(sidecar));
    }

    [Fact]
    public async Task EX11_EX15_EX22_CancelPlanningAndWaitForIdle()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var vm = Create(false, plan: (o,p,t) => { entered.TrySetResult(); t.WaitHandle.WaitOne(); release.Wait(); t.ThrowIfCancellationRequested(); return Planner.Plan(o,p,t); });
        var pending = vm.ExecuteAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(WorkbenchState.DirectPlanning, vm.State);
            Assert.False(vm.CanExecute);
            Assert.False(vm.CanAnalyze);
            await vm.ExecuteAsync();
            vm.Update(vm.Settings with { Mode = ImportMode.Move });
            Assert.Equal(ImportMode.Copy, vm.Settings.Mode);
            vm.Cancel();
            Assert.Equal(WorkbenchState.Cancelling, vm.State);
            Assert.False(vm.CanCancel);
            Assert.False(vm.WaitForIdleAsync().IsCompleted);
        }
        finally { vm.Cancel(); release.Set(); }
        await vm.WaitForIdleAsync();
        await pending;
        Assert.Equal(WorkbenchState.Cancelled, vm.State);
        Assert.Null(vm.LastResult);
    }

    [Fact]
    public async Task EX12_CancelExecutionKeepsRealResults()
    {
        var source = Add();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create(false, ImportMode.Move, execute: (p,r,t) =>
        {
            entered.TrySetResult(); t.WaitHandle.WaitOne();
            return Executor.Execute(p,r,t);
        });
        var pending = vm.ExecuteAsync();
        try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { vm.Cancel(); }
        await pending;
        Assert.True(vm.LastResult!.Cancelled);
        Assert.Equal(ImportStatus.Cancelled, Assert.Single(vm.LastResult.Items).Status);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task EX12_CompletedMovesSurviveCancellation()
    {
        Add("a.jpg"); Add("b.jpg");
        var firstCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create(false, ImportMode.Move, execute: (p,r,t) =>
            Executor.Execute(p, new InlineProgress(progress =>
            {
                r.Report(progress);
                if (progress.Processed == 1) { firstCompleted.TrySetResult(); t.WaitHandle.WaitOne(); }
            }), t));
        var pending = vm.ExecuteAsync();
        try { await firstCompleted.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        finally { vm.Cancel(); }
        await pending;
        var result = vm.LastResult!;
        Assert.True(result.Cancelled);
        var moved = Assert.Single(result.Items.Where(i => i.Status == ImportStatus.Moved));
        var cancelled = Assert.Single(result.Items.Where(i => i.Status == ImportStatus.Cancelled));
        Assert.False(File.Exists(moved.Source));
        Assert.True(File.Exists(moved.Destination));
        Assert.True(File.Exists(cancelled.Source));
    }

    private sealed class InlineProgress(Action<ImportProgress> report) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress p) => report(p);
    }

    [Fact]
    public async Task EX13_PartialSuccessIsExplicit()
    {
        var source = Add("a.jpg");
        Add("b.jpg");
        var sidecar = Path.ChangeExtension(source, ".xmp");
        File.WriteAllText(sidecar, "metadata");
        var fs = new FileSystem();
        var faulty = ForwardingProxy<IFile>.Wrap(fs.File, (method, args) =>
        {
            if (method.Name == "Delete" && Equals(args?[0], sidecar)) throw new IOException("Injected cleanup failure");
            return (false, null);
        });
        var wrapper = ForwardingProxy<IFileSystem>.Wrap(fs, (method, args) =>
            method.Name == "get_File" ? (true, faulty) : (false, null));
        var executor = new ImportExecutor(wrapper, new PhysicalFileIdentityProvider());
        var vm = Create(mode: ImportMode.Move, execute: executor.Execute);
        vm.Update(vm.Settings with { Sidecars = "xmp" });
        await vm.AnalyzeAsync();
        await vm.ExecuteAsync();
        var row = Assert.Single(vm.Files.Where(r => r.Result?.Status == ImportStatus.PartialSuccess));
        Assert.Contains(vm.Files, r => r.Result?.Status == ImportStatus.Moved);
        Assert.Equal(ImportStatus.PartialSuccess, row.Result!.Status);
        Assert.True(row.HasError);
        vm.Selected = row;
        Assert.Contains("PartialSuccess", vm.Properties);
        Assert.Contains("Injected cleanup failure", vm.Properties);
        Assert.Contains("Retained", vm.Properties);
        Assert.True(File.Exists(sidecar));
        Assert.False(File.Exists(source));
        Assert.True(File.Exists(row.ImagePath));
    }

    public class ForwardingProxy<T> : System.Reflection.DispatchProxy where T : class
    {
        private T inner = null!;
        private Func<System.Reflection.MethodInfo, object?[]?, (bool Handled, object? Value)> intercept = null!;
        public static T Wrap(T inner, Func<System.Reflection.MethodInfo, object?[]?, (bool Handled, object? Value)> intercept)
        {
            var proxy = Create<T, ForwardingProxy<T>>();
            var state = (ForwardingProxy<T>)(object)proxy;
            state.inner = inner;
            state.intercept = intercept;
            return proxy;
        }
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            var (handled, value) = intercept(targetMethod!, args);
            if (handled) return value;
            try { return targetMethod!.Invoke(inner, args); }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    [Fact]
    public async Task EX16_EX17_ResultStatisticsAndFilters()
    {
        Add(); Add("second.jpg");
        var vm = Create();
        await vm.AnalyzeAsync();
        await vm.ExecuteAsync();
        Assert.Equal(vm.LastResult!.Items.Length, vm.LastResult.Statistics.Values.Sum());
        var rootNode = Assert.Single(vm.Folders);
        Assert.Equal(Enum.GetValues<ImportStatus>().Length + 1, rootNode.Children.Count);
        vm.Folder = rootNode.Children.Single(n => n.Label == nameof(ImportStatus.Copied));
        Assert.Equal(2, vm.Files.Count);
        vm.Folder = rootNode.Children.Single(n => n.Label == nameof(ImportStatus.Error));
        Assert.Empty(vm.Files);
        vm.Folder = rootNode;
        Assert.Equal(2, vm.Files.Count);
        vm.CloseResults();
        Assert.Null(vm.LastResult);
        Assert.Empty(vm.Files);
        Assert.Equal(WorkbenchState.Initial, vm.State);
        Assert.False(vm.CanExecute);
    }

    [Fact]
    public async Task EX18_EX19_SamePathNewMedia()
    {
        var source = Add();
        var vm = Create(false, ImportMode.Move);
        var saved = vm.Settings;
        await vm.ExecuteAsync();
        var first = vm.LastResult!;
        vm.NextImport();
        Assert.Same(first, vm.LastResult);
        Assert.Equal(saved, vm.Settings);
        Assert.Equal(saved, Store.Load());
        Directory.Delete(Source);
        Directory.CreateDirectory(Source);
        Add("next.jpg");
        await vm.ExecuteAsync();
        Assert.NotEqual(first.PlanId, vm.LastResult!.PlanId);
        Assert.Equal(ImportStatus.Moved, Assert.Single(vm.LastResult.Items).Status);
        Assert.False(File.Exists(source));
        Assert.False(File.Exists(Path.Combine(Source, "next.jpg")));
    }

    [Fact]
    public async Task EX20_MissingSource()
    {
        var vm = Create();
        Add();
        await vm.AnalyzeAsync();
        Directory.Delete(Source, true);
        Assert.False(vm.CanExecute);
        await vm.ExecuteAsync();
        Assert.Contains("unavailable", vm.Message);
        Assert.Null(vm.LastResult);
    }

    [Fact]
    public async Task EX24_EmptyAndNoOp()
    {
        var vm = Create();
        await vm.AnalyzeAsync();
        Assert.False(vm.CanExecute);
        vm.Update(vm.Settings with { Preview = false });
        await vm.ExecuteAsync();
        Assert.Empty(vm.LastResult!.Items);
        Add();
        await vm.ExecuteAsync();
        await vm.ExecuteAsync();
        Assert.Equal(ImportStatus.SkippedIdentical, Assert.Single(vm.LastResult!.Items).Status);
    }

    public void Dispose() => Directory.Delete(root, true);
}
