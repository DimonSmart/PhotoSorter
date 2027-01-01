using PhotoSorterEngine;

namespace PhotoSorter.Workbench;

public sealed partial class WorkbenchViewModel
{
    private readonly Func<ImportPlan, IProgress<ImportProgress>, CancellationToken, ImportResult> execute;
    private TaskCompletionSource? operationFinished;
    private bool importing;
    private readonly System.Diagnostics.Stopwatch executionTime = new();
    private ImportResult? lastResult;
    public ImportResult? LastResult { get => lastResult; private set => SetProperty(ref lastResult, value); }
    public bool IsShowingResults => LastResult != null;
    public bool IsImporting => importing;
    public bool CanEditConfiguration => !IsImporting;
    public bool CanCancel => IsAnalyzing && State != WorkbenchState.Cancelling;
    public bool CanExecute
    {
        get
        {
            if (IsAnalyzing) return false;
            try
            {
                var options = Settings.ToOptions();
                return !Settings.Preview || State == WorkbenchState.Ready && CurrentPlan is { Items.IsEmpty: false } p && p.IsCurrent(options);
            }
            catch (Exception) { return false; }
        }
    }
    public CommunityToolkit.Mvvm.Input.IAsyncRelayCommand ExecuteCommand { get; }
    public CommunityToolkit.Mvvm.Input.IRelayCommand NextImportCommand { get; }
    public CommunityToolkit.Mvvm.Input.IRelayCommand CloseResultsCommand { get; }
    public Task WaitForIdleAsync() => operationFinished?.Task ?? Task.CompletedTask;

    public async Task ExecuteAsync()
    {
        if (IsAnalyzing) return;
        ImportOptions options;
        try { options = Settings.ToOptions(); }
        catch (Exception ex) { Message = ex.Message; Notify(); return; }
        var preview = Settings.Preview;
        var prepared = CurrentPlan;
        if (preview && (State != WorkbenchState.Ready || prepared == null || prepared.Items.IsEmpty || !prepared.IsCurrent(options)))
            return;

        using var cts = new CancellationTokenSource();
        active = cts;
        importing = true;
        operationFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LastResult = null;
        ClearPlan(); // consume the preview before any file operation
        Search = ""; Filter = PreviewFilter.All;
        Message = ""; Progress = null;
        State = preview ? WorkbenchState.Executing : WorkbenchState.DirectPlanning;
        Notify();
        using var reporter = CreateReporter(cts);
        try
        {
            var executingPlan = preview ? prepared! : await Task.Run(() => plan(options, reporter, cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            executionTime.Restart();
            State = WorkbenchState.Executing;
            Progress = new(ImportPhase.Execution, executingPlan.Items.Length, executingPlan.Items.Length, 0, 0, 0, 0, 0, null);
            Notify();
            // Do not cancel the Task itself: the executor must return the actual partial result.
            var result = await Task.Run(() => execute(executingPlan, reporter, cts.Token));
            if (result.PlanId != executingPlan.Id) throw new InvalidOperationException("Result does not belong to the executed plan.");
            await ShowResultsAsync(executingPlan, result);
        }
        catch (OperationCanceledException) { State = WorkbenchState.Cancelled; Message = "Operation cancelled before execution completed."; }
        catch (Exception ex) { State = WorkbenchState.Failed; Message = ex.ToString(); }
        finally { executionTime.Stop(); FinishOperation(); }
    }

    private string ExecutionEstimate(ImportProgress progress)
    {
        var seconds = executionTime.Elapsed.TotalSeconds;
        if (!executionTime.IsRunning || progress.Phase != ImportPhase.Execution || seconds < 1 ||
            progress.Processed <= 0 || progress.Total is not int total || total <= progress.Processed) return "";
        var rate = progress.Processed / seconds;
        var remaining = (total - progress.Processed) / rate;
        return $" · {rate:0.##} files/s · ~{Math.Ceiling(remaining)} s left";
    }

    private async Task ShowResultsAsync(ImportPlan executed, ImportResult result)
    {
        var (projected, warningCount) = await Task.Run(() =>
        {
            var items = executed.Items.ToDictionary(i => i.Id);
            var projected = result.Items.Select(r => new FileRow(items[r.Id], r)).ToArray();
            return (projected, projected.Count(r => r.HasWarning));
        });
        rows = projected;
        LastResult = result;
        var root = new FolderNode("All results", null, rows.Length);
        foreach (var status in Enum.GetValues<ImportStatus>())
            root.Children.Add(new FolderNode(ResultStatusText.Describe(status), null, result.Statistics.GetValueOrDefault(status)) { ResultStatus = status });
        root.Children.Add(new FolderNode("Warnings", null, warningCount) { ResultWarnings = true });
        folders = [root];
        State = WorkbenchState.Results;
        Message = result.Cancelled ? "Import cancelled; completed operations retained." :
            result.Statistics.ContainsKey(ImportStatus.RequiresReplanning) ? "Some operations require a new Analyze." : "Import finished.";
        OnPropertyChanged(nameof(Folders));
        Folder = root;
        await WaitForFileRefreshAsync();
    }

    public void NextImport()
    {
        if (IsAnalyzing || LastResult == null) return;
        State = Settings.Preview ? WorkbenchState.Initial : WorkbenchState.PreviewDisabled;
        Message = "Ready for next import. Last results retained.";
        Notify();
    }

    public void CloseResults()
    {
        if (IsAnalyzing || LastResult == null) return;
        LastResult = null;
        ClearPlan();
        State = Settings.Preview ? WorkbenchState.Initial : WorkbenchState.PreviewDisabled;
        Message = "";
        Notify();
    }

    private static string ResultSummary(ImportResult result) =>
        $"Results · Found {result.Items.Length}" + (result.Cancelled ? " · Cancelled" : "") +
        string.Concat(Enum.GetValues<ImportStatus>().Select(s => Outcome(ResultStatusText.Describe(s), result.Statistics.GetValueOrDefault(s))));

    private static string ResultDetails(ImportItem item, ImportItemResult result) =>
        $"Source: {item.Source}\nPlanned destination: {item.Destination ?? "Unassigned"}\nActual destination: {result.Destination ?? "Not placed"}\nPlanned action: {result.PlannedAction}\nActual status: {result.Status}\nSource removed: {result.SourceRemoved}\nPlanning reason: {new FileRow(item).ReasonText}\n{new FileRow(item).MatchText}\n" +
        (result.Status == ImportStatus.RequiresReplanning ? "Analyze again before retrying.\n" : "") +
        string.Concat(result.Sidecars.Select(s => $"Sidecar: {s.Path} — {(s.Deleted ? "Deleted" : "Retained")} {s.Diagnostic?.Message}\n")) +
        string.Join("\n", result.Diagnostics.Select(d => $"{(d.IsError ? "Error" : "Warning")} ({d.Code}): {d.Message}"));

    private CoalescedProgress CreateReporter(CancellationTokenSource cts)
    {
        var ui = new Progress<ImportProgress>(p =>
        {
            if (ReferenceEquals(active, cts) && (State != WorkbenchState.Executing || p.Phase == ImportPhase.Execution)) { Progress = p; OnPropertyChanged(nameof(Status)); }
        });
        return new CoalescedProgress(ui);
    }

    // Preserve the most recent report, even when the next file takes a long time.
    // The timer never touches the UI directly: Progress posts to its captured context.
    private sealed class CoalescedProgress : IProgress<ImportProgress>, IDisposable
    {
        private ImportProgress? latest;
        private readonly Timer timer;

        public CoalescedProgress(IProgress<ImportProgress> target) =>
            timer = new Timer(_ =>
            {
                if (Interlocked.Exchange(ref latest, null) is { } value) target.Report(value);
            }, null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));

        public void Report(ImportProgress p) => Interlocked.Exchange(ref latest, p);
        public void Dispose() => timer.Dispose();
    }

    private void FinishOperation()
    {
        active = null;
        importing = false;
        var completion = operationFinished;
        operationFinished = null;
        Notify();
        completion?.TrySetResult();
    }
}

public static class ResultStatusText
{
    public static string Describe(ImportStatus status) => status switch
    {
        ImportStatus.AlreadyInPlace => "Already in place",
        ImportStatus.SkippedIdentical => "Identical file exists",
        ImportStatus.SkippedVisualDuplicate => "Same image exists — source retained",
        ImportStatus.DuplicateRemoved => "Duplicate removed",
        ImportStatus.RequiresReplanning => "Requires replanning",
        ImportStatus.PartialSuccess => "Partial success",
        _ => status.ToString()
    };
}
