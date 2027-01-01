using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoSorterEngine;
using PhotoSorterEngine.Interfaces;
using System.Globalization;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorter.Workbench;

public enum PreviewView { Grid, Table }
public enum PreviewFilter { All, ToCopy, ToMove, AlreadyInPlace, Duplicates, Skipped, Warnings, Errors }
public enum PreviewSort { Name, Date, DateSource, Destination, Action, Status, Size }

public enum WorkbenchState { Initial, Analyzing, Ready, Empty, Stale, Cancelled, Failed, PreviewDisabled, DirectPlanning, Executing, Cancelling, Results }

public sealed class FolderNode(string label, string? path, int count = 0)
{
    public string Label { get; } = label;
    public string? Path { get; } = path;
    internal List<int>? PreviewItemIds { get; set; }
    internal ImportStatus? ResultStatus { get; init; }
    internal bool ResultWarnings { get; init; }
    public int Count { get; set; } = count;
    public List<FolderNode> Children { get; } = [];
    public int Warnings { get; set; }
    public int Errors { get; set; }
    public string Caption => $"{Label} ({Count})" + (Warnings > 0 ? $" · ⚠ {Warnings}" : "") + (Errors > 0 ? $" · ! {Errors}" : "");
    public override string ToString() => Caption;
}

public sealed record FileRow(ImportItem Item, ImportItemResult? Result = null)
{
    public string Name => Path.GetFileName(Item.Source);
    public string Date => Item.DateAnalysis?.OrganizationDate?.ToString("yyyy-MM-dd") ?? "—";
    public string DateSource => Item.DateAnalysis?.Selected is { } c ? $"{c.Source} / {c.TagName}" : "—";
    public string Destination => Result is null ? Item.Destination ?? "Unassigned" : Result.Destination ?? "Not placed";
    public string ImagePath => Result?.Status is ImportStatus.SkippedIdentical or ImportStatus.SkippedVisualDuplicate or ImportStatus.AlreadyInPlace
        ? Item.Source : Result?.Destination ?? Item.Source;
    public FileSnapshot? ImageSnapshot => ImagePath == Item.Source ? Item.SourceSnapshot : Item.DestinationSnapshot ?? Item.SourceSnapshot;
    public string Action => Item.Action switch
    {
        ImportAction.Copy => "Copy",
        ImportAction.Move => "Move",
        ImportAction.AlreadyInPlace => "Keep — already in place",
        ImportAction.SkipIdentical => "Skip — exact copy",
        ImportAction.SkipVisualDuplicate => "Skip — same image",
        ImportAction.RemoveDuplicateSource => "Remove exact duplicate source",
        ImportAction.Skip => "Skip",
        _ => "Error"
    };
    public string ReasonText => Item.Reason switch
    {
        ImportReason.IdenticalContent => "Byte-for-byte identical file found.",
        ImportReason.SameImage => "Decoded pixels are identical; file encoding or metadata differs.",
        ImportReason.RotatedImage => Item.Match?.RotationDegrees is int degrees && degrees > 0
            ? $"Same image, rotated by {degrees}°." + (Item.Match.Kind == MediaMatchKind.Reencoded ? " Matching capture time; re-encoded." : "") : "Same pixels with different orientation metadata.",
        ImportReason.ReencodedImage => "Matching capture time and very similar pixels after re-encoding.",
        ImportReason.NameConflictResolved => "Name collision; both files will be retained using a unique destination name.",
        ImportReason.NoDate => "No suitable capture date; source retained.",
        ImportReason.SameFile or ImportReason.AlreadyInPlace => "Already located in the intended library.",
        ImportReason.Organize => "New file; will be imported.",
        _ => Item.Reason.ToString()
    };
    public string WarningText => string.Join("\n", (Item.NameConflictResolved ? new[] { "Warning: Destination name conflict resolved; keeping both files." } : [])
        .Concat((Result?.Diagnostics ?? Item.Diagnostics).Select(d => $"{(d.IsError ? "Error" : "Warning")}: {d.Message}")));
    public string MatchText => Item.Match is not { } m ? "" :
        $"Matched file: {m.Path}" + (m.MeanDifference is double difference ? $" · Mean RGB difference {difference:F2}" : "");
    public FileRow? MatchedPhoto => Item.Match is { } m && (Item.MatchSnapshot ?? Item.DestinationSnapshot) is { } snapshot && IsPhoto
        ? new FileRow(Item with { Source = m.Path, SourceSnapshot = snapshot, Destination = null, Match = null, MatchSnapshot = null })
        : null;
    public bool HasWarning => Item.NameConflictResolved || (Result?.Diagnostics ?? Item.Diagnostics).Any(d => !d.IsError);
    public bool HasError => Result is { } result ? result.Status is ImportStatus.Error or ImportStatus.RequiresReplanning or ImportStatus.PartialSuccess : Item.Action == ImportAction.Error || Item.Diagnostics.Any(d => d.IsError);
    public string Attention => Result is not null ? ResultStatusText.Describe(Result.Status) + (HasWarning ? " · Warning" : "") : HasError ? "Error" + (HasWarning ? " · Warning" : "") : HasWarning ? "Warning" : "OK";
    public string Size => Item.Size is long size ? $"{size:N0} B" : "—";
    public bool IsPhoto => Item.MediaType == MediaType.Images || Path.GetExtension(Item.Source).Equals(".insp", StringComparison.OrdinalIgnoreCase);
    public string Caption => $"{Name}  |  {Item.MediaType}  |  {Item.Action}  |  {Item.DateAnalysis?.OrganizationDate?.ToString("yyyy-MM-dd") ?? "—"}  |  {Item.Diagnostics.Count(d => d.IsError)} errors / {Item.Diagnostics.Count(d => !d.IsError)} warnings";
}

public sealed partial class WorkbenchViewModel : ObservableObject
{
    private readonly Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan> plan;
    private readonly IRenamer renamer;
    private readonly SettingsStore store;
    private WorkbenchSettings settings;
    private bool settingsDirty;
    private CancellationTokenSource? active;
    private long revision;
    private ImportPlan? currentPlan;
    private WorkbenchState state;
    private string message = "";
    private ImportProgress? progress;
    private FolderNode? folder;
    private FileRow? selected;
    private FileRow[] rows = [];
    private CancellationTokenSource? refreshCancellation;
    private Task fileRefresh = Task.CompletedTask;
    public Task WaitForFileRefreshAsync() => fileRefresh;
    private IReadOnlyList<FileRow> files = [];
    private IReadOnlyList<FolderNode> folders = [];
    private string search = "";
    private PreviewFilter filter;
    private PreviewSort sort = PreviewSort.Name;
    private bool descending;
    private PreviewView view = PreviewView.Grid;

    public WorkbenchViewModel(ImportPlanner planner, IRenamer renamer, SettingsStore store)
        : this(planner.Plan, renamer, store) { }

    public WorkbenchViewModel(ImportPlanner planner, ImportExecutor executor, IRenamer renamer, SettingsStore store)
        : this(planner.Plan, renamer, store, executor.Execute) { }

    public WorkbenchViewModel(Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan> plan,
        IRenamer renamer, SettingsStore store,
        Func<ImportPlan, IProgress<ImportProgress>, CancellationToken, ImportResult>? execute = null)
    {
        this.execute = execute ?? new ImportExecutor(new System.IO.Abstractions.FileSystem()).Execute;
        this.plan = plan; this.renamer = renamer; this.store = store;
        settings = store.Load();
        state = settings.Preview ? WorkbenchState.Initial : WorkbenchState.PreviewDisabled;
        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, () => CanAnalyze);
        CancelCommand = new RelayCommand(Cancel, () => CanCancel);
        ExecuteCommand = new AsyncRelayCommand(ExecuteAsync, () => CanExecute);
        NextImportCommand = new RelayCommand(NextImport, () => !IsAnalyzing && LastResult != null);
        CloseResultsCommand = new RelayCommand(CloseResults, () => !IsAnalyzing && LastResult != null);
    }

    public IAsyncRelayCommand AnalyzeCommand { get; }
    public IRelayCommand CancelCommand { get; }
    public WorkbenchSettings Settings => settings;
    public ImportPlan? CurrentPlan { get => currentPlan; private set => SetProperty(ref currentPlan, value); }
    public WorkbenchState State { get => state; private set => SetProperty(ref state, value); }
    public string Message { get => message; private set => SetProperty(ref message, value); }
    public ImportProgress? Progress { get => progress; private set => SetProperty(ref progress, value); }
    public bool IsAnalyzing => active != null;
    public bool CanAnalyze => !IsAnalyzing && Validation == "";
    public string Validation
    {
        get { try { _ = settings.ToOptions(); return ""; } catch (Exception ex) { return ex.Message; } }
    }
    public string Example
    {
        get
        {
            try { return renamer.Rename("IMG_4821.JPG", new DateTime(2024, 4, 14),
                string.IsNullOrWhiteSpace(settings.Destination) ? "Photos" : settings.Destination,
                string.Join(Path.DirectorySeparatorChar, settings.Pattern.Replace("%Comment%", "", StringComparison.OrdinalIgnoreCase).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)),
                CultureInfo.GetCultureInfo(settings.Culture)); }
            catch (Exception ex) { return ex.Message; }
        }
    }

    public void Update(WorkbenchSettings next)
    {
        if (settings == next) return;
        if (IsImporting)
            next = settings with { LeftWidth = next.LeftWidth, RightWidth = next.RightWidth, WindowWidth = next.WindowWidth, WindowHeight = next.WindowHeight };
        if (settings == next) return;
        bool affectsPlan = settings with { LeftWidth = next.LeftWidth, RightWidth = next.RightWidth,
            WindowWidth = next.WindowWidth, WindowHeight = next.WindowHeight } != next;
        settings = next;
        settingsDirty = true;
        if (!affectsPlan)
        {
            OnPropertyChanged(nameof(Settings));
            return;
        }
        if (affectsPlan)
        {
            revision++;
            if (!IsAnalyzing && CurrentPlan != null)
            {
                ClearPlan();
                State = WorkbenchState.Stale;
            }
        }
        if (!IsAnalyzing && !next.Preview && !IsShowingResults) State = WorkbenchState.PreviewDisabled;
        else if (!IsAnalyzing && next.Preview && State == WorkbenchState.PreviewDisabled)
            State = CurrentPlan == null ? WorkbenchState.Initial : CurrentPlan.Items.IsEmpty ? WorkbenchState.Empty : WorkbenchState.Ready;
        FlushSettings();
        Notify();
    }

    public void FlushSettings()
    {
        if (!settingsDirty) return;
        try { store.Save(settings); settingsDirty = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "Settings: " + ex.Message; }
    }

    public void RefreshValidation() => Notify();

    public async Task AnalyzeAsync()
    {
        if (IsAnalyzing) return;
        ImportOptions options;
        try { options = settings.ToOptions(); }
        catch (Exception ex) { Message = ex.Message; Notify(); return; }
        var snapshotRevision = revision;
        using var cts = new CancellationTokenSource();
        active = cts;
        operationFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LastResult = null;
        ClearPlan();
        State = WorkbenchState.Analyzing; Message = ""; Progress = null; Notify();
        using var reporter = CreateReporter(cts);
        try
        {
            var (result, projectedRows, projectedFolders) = await Task.Run(() =>
            {
                var result = plan(options, reporter, cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                var projectedRows = result.Items.Select(i => new FileRow(i)).ToArray();
                var projectedFolders = BuildFolders(result, projectedRows);
                return (result, projectedRows, projectedFolders);
            }, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (snapshotRevision != revision || !result.IsCurrent(settings.ToOptions()))
                State = WorkbenchState.Stale;
            else
            {
                CurrentPlan = result;
                State = !settings.Preview ? WorkbenchState.PreviewDisabled : result.Items.IsEmpty ? WorkbenchState.Empty : WorkbenchState.Ready;
                rows = projectedRows;
                folders = projectedFolders;
                OnPropertyChanged(nameof(Folders));
                Folder = folders[0];
                await WaitForFileRefreshAsync();
                cts.Token.ThrowIfCancellationRequested();
                if (snapshotRevision != revision) { ClearPlan(); State = WorkbenchState.Stale; }
            }
        }
        catch (OperationCanceledException) { ClearPlan(); State = WorkbenchState.Cancelled; }
        catch (Exception ex) { State = WorkbenchState.Failed; Message = ex.Message; }
        finally { FinishOperation(); }
    }

    public void Cancel()
    {
        if (!CanCancel) return;
        State = WorkbenchState.Cancelling;
        active!.Cancel();
        Notify();
    }
    private void ClearPlan()
    {
        CurrentPlan = null;
        rows = []; folders = []; folder = null;
        Selected = null;
        OnPropertyChanged(nameof(Folder)); OnPropertyChanged(nameof(Folders));
        RefreshFiles();
    }
    private void Notify()
    {
        foreach (var name in new[] { nameof(Settings), nameof(Validation), nameof(Example), nameof(Status), nameof(Summary),
            nameof(IsAnalyzing), nameof(IsImporting), nameof(CanAnalyze), nameof(CanExecute), nameof(CanCancel), nameof(IsShowingResults), nameof(LastResult), nameof(CanEditConfiguration), nameof(Progress), nameof(State), nameof(Message), nameof(PreviewMessage), nameof(FileCount) })
            OnPropertyChanged(name);
        AnalyzeCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged(); ExecuteCommand.NotifyCanExecuteChanged(); NextImportCommand.NotifyCanExecuteChanged(); CloseResultsCommand.NotifyCanExecuteChanged();
    }

    public string Status => IsAnalyzing && Progress is { } p
        ? $"{(State == WorkbenchState.Cancelling ? "Cancelling…" : p.Phase.ToString())}: {p.Processed} / {p.Total?.ToString() ?? "?"}{ExecutionEstimate(p)} — {p.CurrentFile}\nSuccessful: {p.Successful} · Skipped: {p.Skipped} · Warnings: {p.Warnings} · Errors: {p.Errors}"
        : State + (string.IsNullOrEmpty(Message) ? "" : ": " + Message);

    public string Summary => LastResult is { } result ? ResultSummary(result) : CurrentPlan is not { } p ? "No current plan" :
        $"Discovered {p.Items.Length}" + Outcome("Copy", Count(ImportAction.Copy)) + Outcome("Move", Count(ImportAction.Move)) +
        Outcome("In place", Count(ImportAction.AlreadyInPlace)) + Outcome("Duplicate removal", Count(ImportAction.RemoveDuplicateSource)) +
        Outcome("Already imported", Count(ImportAction.SkipIdentical) + Count(ImportAction.SkipVisualDuplicate)) +
        Outcome("Other skipped", Count(ImportAction.Skip)) +
        Outcome("Files with warnings", folders.FirstOrDefault()?.Warnings ?? 0) +
        Outcome("Files with errors", folders.FirstOrDefault()?.Errors ?? 0);

    private static string Outcome(string label, int count) => count == 0 ? "" : $"    {label} {count}";

    public string ExecutionLabel
    {
        get
        {
            if (!Settings.Preview) return $"{Settings.Mode} without preview";
            if (CurrentPlan == null || Count(ImportAction.RemoveDuplicateSource) > 0) return "Apply changes";
            var count = Count(ImportAction.Copy) + Count(ImportAction.Move);
            return count == 0 ? "Apply changes" : $"{Settings.Mode} {count} {(count == 1 ? "file" : "files")}";
        }
    }

    public int FilterCount(PreviewFilter filter) => rows.Count(row => MatchesFilter(row, filter));

    private int Count(ImportAction action) => CurrentPlan?.Statistics.GetValueOrDefault(action) ?? 0;

    public IReadOnlyList<FolderNode> Folders => folders;
    private static IReadOnlyList<FolderNode> BuildFolders(ImportPlan plan, IReadOnlyList<FileRow> rows)
    {
        var root = new FolderNode("All files", null) { PreviewItemIds = [] };
        var groups = new Dictionary<string, FolderNode>(StringComparer.Ordinal);
        var lookup = new Dictionary<(string Group, string Key), FolderNode>();
        foreach (var row in rows)
        {
            Add(root, row);
            (string groupLabel, string? reasonLabel, bool folders) = row.Item.Action switch
            {
                ImportAction.Copy => ("To copy", row.Item.Match?.Kind == MediaMatchKind.PossibleMatch ? "Review — keep both" : null, true),
                ImportAction.Move => ("To move", row.Item.Match?.Kind == MediaMatchKind.PossibleMatch ? "Review — keep both" : null, true),
                ImportAction.AlreadyInPlace => ("Already imported", "Already in place", false),
                ImportAction.SkipIdentical => ("Already imported", "Exact file copies", false),
                ImportAction.SkipVisualDuplicate => ("Already imported", row.Item.Reason switch
                {
                    ImportReason.RotatedImage => "Rotated images",
                    ImportReason.ReencodedImage => "Re-encoded images",
                    _ => "Same pixels / metadata changed"
                }, false),
                ImportAction.RemoveDuplicateSource => ("Remove exact duplicate sources", null, false),
                ImportAction.Skip => ("Other skipped", "No suitable date", false),
                _ => ("Errors", null, false)
            };
            if (!groups.TryGetValue(groupLabel, out var group))
            {
                group = new FolderNode(groupLabel, null) { PreviewItemIds = [] };
                groups.Add(groupLabel, group);
                root.Children.Add(group);
            }
            Add(group, row);
            if (reasonLabel is not null)
            {
                if (!lookup.TryGetValue((groupLabel, reasonLabel), out var reason))
                {
                    reason = new FolderNode(reasonLabel, null) { PreviewItemIds = [] };
                    lookup.Add((groupLabel, reasonLabel), reason);
                    group.Children.Add(reason);
                }
                Add(reason, row);
                group = reason;
                groupLabel += "/" + reasonLabel;
            }
            if (!folders || row.Item.Destination is not { } target) continue;
            var keyParts = plan.DestinationFolderKeys[row.Item.Id].Split('/', StringSplitOptions.RemoveEmptyEntries);
            var labels = new Stack<string>();
            var current = Path.GetDirectoryName(target)!;
            for (int i = 0; i < keyParts.Length; i++)
            {
                labels.Push(Path.GetFileName(current));
                current = Path.GetDirectoryName(current)!;
            }
            var node = group;
            var path = plan.Options.DestinationDirectory;
            var prefix = "";
            if (keyParts.Length == 0)
            {
                if (!lookup.TryGetValue((groupLabel, ""), out var direct))
                {
                    direct = new FolderNode(".", path) { PreviewItemIds = [] };
                    lookup.Add((groupLabel, ""), direct);
                    node.Children.Add(direct);
                }
                Add(direct, row);
                continue;
            }
            foreach (var part in keyParts)
            {
                var label = labels.Pop();
                path = Path.Combine(path, label);
                prefix += "/" + part;
                if (!lookup.TryGetValue((groupLabel, prefix), out var child))
                {
                    child = new FolderNode(label, path) { PreviewItemIds = [] };
                    lookup.Add((groupLabel, prefix), child);
                    node.Children.Add(child);
                }
                Add(child, row);
                node = child;
            }
        }
        foreach (var node in lookup.Values.Concat(groups.Values))
            node.Children.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Label, b.Label));
        string[] order = ["To copy", "To move", "Already imported", "Remove exact duplicate sources", "Other skipped", "Errors"];
        root.Children.Sort((a, b) => Array.IndexOf(order, a.Label).CompareTo(Array.IndexOf(order, b.Label)));
        return [root];

        static void Add(FolderNode node, FileRow row)
        {
            node.PreviewItemIds!.Add(row.Item.Id);
            node.Count++;
            if (row.HasWarning) node.Warnings++;
            if (row.HasError) node.Errors++;
        }
    }

    public FolderNode? Folder
    {
        get => folder;
        set { if (SetProperty(ref folder, value)) RefreshFiles(); }
    }
    public string Search
    {
        get => search;
        set { if (SetProperty(ref search, value ?? "")) RefreshFiles(); }
    }
    public PreviewFilter Filter
    {
        get => filter;
        set { if (SetProperty(ref filter, value)) RefreshFiles(); }
    }
    public PreviewSort Sort
    {
        get => sort;
        set { if (SetProperty(ref sort, value)) RefreshFiles(); }
    }
    public bool Descending
    {
        get => descending;
        set { if (SetProperty(ref descending, value)) RefreshFiles(); }
    }
    public PreviewView View
    {
        get => view;
        set => SetProperty(ref view, value);
    }
    public IReadOnlyList<FileRow> Files => files;
    public string FileCount => $"{Files.Count:N0} / {rows.Length:N0} files";
    public string PreviewMessage => IsShowingResults ? (Files.Count == 0 ? "No matching results." : "") : State switch
    {
        WorkbenchState.Initial => "No preview. Choose folders and Analyze.",
        WorkbenchState.Analyzing => "Analyzing media…",
        WorkbenchState.Empty => "No files to process.",
        WorkbenchState.Stale => "Preview invalidated. Analyze again.",
        WorkbenchState.Failed => "Operation failed: " + Message,
        WorkbenchState.Cancelled => "Operation cancelled.",
        WorkbenchState.DirectPlanning => "Planning import…",
        WorkbenchState.Executing => "Executing import…",
        WorkbenchState.Cancelling => "Cancelling…",
        WorkbenchState.PreviewDisabled => "Preview disabled. Choose Execute to import directly.",
        _ => Files.Count == 0 ? "No matching files." : ""
    };

    private void RefreshFiles()
    {
        refreshCancellation?.Cancel();
        var cts = new CancellationTokenSource();
        refreshCancellation = cts;
        var snapshot = rows;
        var selectedFolder = folder;
        var query = search;
        var selectedFilter = filter;
        var selectedSort = sort;
        var reverse = descending;
        var results = IsShowingResults;
        fileRefresh = RefreshFilesAsync();

        async Task RefreshFilesAsync()
        {
            try
            {
                FileRow[] Compute() => QueryFiles(snapshot, selectedFolder, query,
                    selectedFilter, selectedSort, reverse, results, cts.Token);
                FileRow[] updated;
                if (snapshot.Length >= 1000)
                {
                    await Task.Delay(80, cts.Token);
                    updated = await Task.Run(Compute, cts.Token);
                }
                else updated = Compute();
                if (!ReferenceEquals(refreshCancellation, cts) || cts.IsCancellationRequested) return;
                files = updated;
                if (selected != null && !files.Any(r => ReferenceEquals(r, selected))) Selected = null;
                OnPropertyChanged(nameof(Files)); OnPropertyChanged(nameof(FileCount)); OnPropertyChanged(nameof(PreviewMessage));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (ReferenceEquals(refreshCancellation, cts)) Message = "File list: " + ex.Message; }
            finally
            {
                if (ReferenceEquals(refreshCancellation, cts)) refreshCancellation = null;
                cts.Dispose();
            }
        }
    }

    private static FileRow[] QueryFiles(FileRow[] rows, FolderNode? folder, string search,
        PreviewFilter filter, PreviewSort sort, bool descending, bool showingResults, CancellationToken token)
    {
        var matching = rows.Where(r =>
        {
            token.ThrowIfCancellationRequested();
            return (showingResults ? (folder?.ResultStatus is not { } status || r.Result?.Status == status) && (folder?.ResultWarnings != true || r.HasWarning) : (folder?.PreviewItemIds is not { } ids || ids.BinarySearch(r.Item.Id) >= 0)) && r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) && (showingResults || MatchesFilter(r, filter));
        });
        IOrderedEnumerable<FileRow> Order<T>(Func<FileRow, T> key, IComparer<T>? comparer = null) =>
            descending ? matching.OrderByDescending(key, comparer) : matching.OrderBy(key, comparer);
        var ordered = sort switch
        {
            PreviewSort.Date => Order(r => r.Item.DateAnalysis?.OrganizationDate),
            PreviewSort.DateSource => Order(r => r.DateSource, StringComparer.OrdinalIgnoreCase),
            PreviewSort.Destination => Order(r => r.Destination, StringComparer.OrdinalIgnoreCase),
            PreviewSort.Action => Order(r => r.Action, StringComparer.OrdinalIgnoreCase),
            PreviewSort.Status => Order(r => r.Result is { } result ? (int)result.Status : r.HasError ? 2 : r.HasWarning ? 1 : 0),
            PreviewSort.Size => Order(r => r.Item.Size),
            _ => Order(r => r.Name, StringComparer.OrdinalIgnoreCase)
        };
        var updated = ordered.ThenBy(r => r.Item.Id).ToArray();
        token.ThrowIfCancellationRequested();
        return updated;
    }

    private static bool MatchesFilter(FileRow row, PreviewFilter filter) => filter switch
    {
        PreviewFilter.ToCopy => row.Item.Action == ImportAction.Copy,
        PreviewFilter.ToMove => row.Item.Action == ImportAction.Move,
        PreviewFilter.AlreadyInPlace => row.Item.Action == ImportAction.AlreadyInPlace,
        PreviewFilter.Duplicates => row.Item.Action is ImportAction.SkipIdentical or ImportAction.RemoveDuplicateSource or ImportAction.SkipVisualDuplicate,
        PreviewFilter.Skipped => row.Item.Action is ImportAction.Skip or ImportAction.SkipIdentical or ImportAction.SkipVisualDuplicate,
        PreviewFilter.Warnings => row.HasWarning,
        PreviewFilter.Errors => row.HasError,
        _ => true
    };

    public FileRow? Selected
    {
        get => selected;
        set
        {
            if (value != null && !files.Any(r => ReferenceEquals(r, value))) return;
            if (SetProperty(ref selected, value))
            {
                OnPropertyChanged(nameof(Properties)); OnPropertyChanged(nameof(Dates)); OnPropertyChanged(nameof(DateCandidates));
            }
        }
    }
    public IReadOnlyList<MediaDateCandidate> DateCandidates => Selected?.Item.DateAnalysis?.Candidates ?? [];
    public string Properties => Selected?.Result is { } result ? ResultDetails(Selected.Item, result) : Selected?.Item is not { } i ? "Select a file" :
        $"{Path.GetFileName(i.Source)}\nSource: {i.Source}\nDestination: {i.Destination ?? "Unassigned"}\nSize: {i.Size?.ToString("N0") ?? "Unknown"} bytes\nFormat: {Path.GetExtension(i.Source)} · {i.MediaType}\nAction: {Selected.Action}\nReason: {Selected.ReasonText}\n{Selected.MatchText}\n{Selected.WarningText}\nOrganization date: {i.DateAnalysis?.OrganizationDate}\nSelected source: {i.DateAnalysis?.Selected?.Source} / {i.DateAnalysis?.Selected?.TagName}\nTimezone certainty: {i.DateAnalysis?.Selected?.TimeZoneCertainty.ToString() ?? "Unknown"}\n" +
        (i.ExistingConflict is { } conflict ? $"Existing conflict: {conflict.Path}\n" : "") +
        string.Concat((i.DateAnalysis?.Properties ?? []).Select(p => $"{p.Name}: {p.Value}\n"));
    public string Dates => Selected?.Item is not { } i ? "Select a file" : i.DateAnalysis is not { } a ? "No date analysis" :
        $"Organization date: {a.OrganizationDate?.ToString("yyyy-MM-dd") ?? "None"}\n\n" +
        string.Join("\n\n", a.Candidates.Select(c => $"{(c.SelectionStatus == DateSelectionStatus.Selected ? "SELECTED — " : "")}{c.Source} / {c.TagName}\n{c.Date?.ToString("yyyy-MM-dd") ?? "Unknown date"} {c.Time?.ToString("HH:mm:ss.fffffff") ?? "Time unspecified"}\nOffset: {c.UtcOffset?.ToString() ?? "Unspecified"} · {c.TimeZoneCertainty}\n{c.SemanticKind} · {c.SelectionStatus} · {c.ReasonCode}\nRaw: {c.RawValue}"));
}
