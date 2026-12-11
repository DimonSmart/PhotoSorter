using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PhotoSorterEngine;
using PhotoSorterEngine.Interfaces;
using System.Globalization;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorter.Workbench;

public enum WorkbenchState { Initial, Analyzing, Ready, Empty, Stale, Cancelled, Failed, PreviewDisabled }

public sealed class FolderNode(string label, string? path, int count = 0)
{
    public string Label { get; } = label;
    public string? Path { get; } = path;
    public int Count { get; set; } = count;
    public List<FolderNode> Children { get; } = [];
    public string Caption => $"{Label} ({Count})";
    public override string ToString() => Caption;
}

public sealed record FileRow(ImportItem Item)
{
    public string Name => Path.GetFileName(Item.Source);
    public string Caption => $"{Name}  |  {Item.MediaType}  |  {Item.Action}  |  {Item.DateAnalysis?.OrganizationDate?.ToString("yyyy-MM-dd") ?? "—"}  |  {Item.Diagnostics.Count(d => d.IsError)} errors / {Item.Diagnostics.Count(d => !d.IsError)} warnings";
}

public sealed class WorkbenchViewModel : ObservableObject
{
    private readonly Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan> plan;
    private readonly IRenamer renamer;
    private readonly SettingsStore store;
    private WorkbenchSettings settings;
    private CancellationTokenSource? active;
    private long revision;
    private ImportPlan? currentPlan;
    private WorkbenchState state;
    private string message = "";
    private ImportProgress? progress;
    private FolderNode? folder;
    private FileRow? selected;

    public WorkbenchViewModel(ImportPlanner planner, IRenamer renamer, SettingsStore store)
        : this(planner.Plan, renamer, store) { }

    public WorkbenchViewModel(Func<ImportOptions, IProgress<ImportProgress>, CancellationToken, ImportPlan> plan,
        IRenamer renamer, SettingsStore store)
    {
        this.plan = plan; this.renamer = renamer; this.store = store;
        settings = store.Load();
        state = settings.Preview ? WorkbenchState.Initial : WorkbenchState.PreviewDisabled;
        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, () => CanAnalyze);
        CancelCommand = new RelayCommand(() => active?.Cancel(), () => IsAnalyzing);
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
        bool affectsPlan = settings with { Preview = next.Preview, LeftWidth = next.LeftWidth, RightWidth = next.RightWidth,
            WindowWidth = next.WindowWidth, WindowHeight = next.WindowHeight } != next;
        settings = next;
        if (affectsPlan)
        {
            revision++;
            if (!IsAnalyzing && CurrentPlan != null)
            {
                ClearPlan();
                State = WorkbenchState.Stale;
            }
        }
        if (!IsAnalyzing && !next.Preview) State = WorkbenchState.PreviewDisabled;
        else if (!IsAnalyzing && State == WorkbenchState.PreviewDisabled)
            State = CurrentPlan == null ? WorkbenchState.Initial : CurrentPlan.Items.IsEmpty ? WorkbenchState.Empty : WorkbenchState.Ready;
        try { store.Save(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "Settings: " + ex.Message; }
        Notify();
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
        ClearPlan();
        State = WorkbenchState.Analyzing; Message = ""; Progress = null; Notify();
        var reporter = new Progress<ImportProgress>(p =>
        {
            if (ReferenceEquals(active, cts)) { Progress = p; OnPropertyChanged(nameof(Status)); }
        });
        try
        {
            var result = await Task.Run(() => plan(options, reporter, cts.Token), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (snapshotRevision != revision || !result.IsCurrent(settings.ToOptions()))
                State = WorkbenchState.Stale;
            else
            {
                CurrentPlan = result;
                State = !settings.Preview ? WorkbenchState.PreviewDisabled : result.Items.IsEmpty ? WorkbenchState.Empty : WorkbenchState.Ready;
                Folder = null;
                OnPropertyChanged(nameof(Folders));
                OnPropertyChanged(nameof(Files));
            }
        }
        catch (OperationCanceledException) { State = WorkbenchState.Cancelled; }
        catch (Exception ex) { State = WorkbenchState.Failed; Message = ex.Message; }
        finally { active = null; Notify(); }
    }

    public void Cancel() => active?.Cancel();
    private void ClearPlan()
    {
        CurrentPlan = null;
        Folder = null; Selected = null;
        OnPropertyChanged(nameof(Folders)); OnPropertyChanged(nameof(Files));
    }
    private void Notify()
    {
        foreach (var name in new[] { nameof(Settings), nameof(Validation), nameof(Example), nameof(Status), nameof(Summary),
            nameof(IsAnalyzing), nameof(CanAnalyze), nameof(Progress), nameof(State), nameof(Message) })
            OnPropertyChanged(name);
        AnalyzeCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged();
    }

    public string Status => State == WorkbenchState.Analyzing && Progress is { } p
        ? $"{p.Phase}: {p.Processed} / {p.Total?.ToString() ?? "?"} — {p.CurrentFile}"
        : State + (string.IsNullOrEmpty(Message) ? "" : ": " + Message);

    public string Summary => CurrentPlan is not { } p ? "No current plan" :
        $"Discovered {p.Items.Length}    Copy {Count(ImportAction.Copy)}    Move {Count(ImportAction.Move)}    In place {Count(ImportAction.AlreadyInPlace)}    Duplicate removal {Count(ImportAction.RemoveDuplicateSource)}    Skipped {Count(ImportAction.Skip) + Count(ImportAction.SkipIdentical)}    Errors {Count(ImportAction.Error)}\n" +
        $"Files with warnings {p.Items.Count(i => i.Diagnostics.Any(d => !d.IsError))} · Files with errors {p.Items.Count(i => i.Diagnostics.Any(d => d.IsError))} · Diagnostics: {p.Diagnostics.Count(d => !d.IsError)} warnings / {p.Diagnostics.Count(d => d.IsError)} errors" +
        string.Concat(p.Diagnostics.Where(d => d.ItemId == null).Select(d => "\n" + d.Message));
    private int Count(ImportAction action) => CurrentPlan?.Statistics.GetValueOrDefault(action) ?? 0;

    public IReadOnlyList<FolderNode> Folders
    {
        get
        {
            if (CurrentPlan is not { } p) return [];
            var root = new FolderNode("All files", null, p.Items.Length);
            var unassigned = new FolderNode("Unassigned", "", p.Items.Count(i => i.Destination == null));
            foreach (var pair in p.DestinationFolders.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var node = root;
                var path = p.Options.DestinationDirectory;
                var relative = Path.GetRelativePath(path, pair.Key);
                foreach (var part in relative == "." ? new[] { "." } : relative.Split(Path.DirectorySeparatorChar))
                {
                    path = Path.GetFullPath(Path.Combine(path, part));
                    var child = node.Children.FirstOrDefault(c => c.Path == path);
                    if (child == null) { child = new(part, path); node.Children.Add(child); }
                    child.Count += pair.Value; node = child;
                }
            }
            return [root, unassigned];
        }
    }

    public FolderNode? Folder
    {
        get => folder;
        set { if (SetProperty(ref folder, value)) { Selected = null; OnPropertyChanged(nameof(Files)); } }
    }
    public IReadOnlyList<FileRow> Files => CurrentPlan is not { } p ? [] :
        p.Items.Where(i => folder?.Path switch
        {
            null => true,
            "" => i.Destination == null,
            var path => i.Destination != null && IsWithin(path, Path.GetDirectoryName(i.Destination!)!)
        }).Select(i => new FileRow(i)).ToArray();

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public FileRow? Selected
    {
        get => selected;
        set { if (SetProperty(ref selected, value)) { OnPropertyChanged(nameof(Properties)); OnPropertyChanged(nameof(Dates)); } }
    }
    public string Properties => Selected?.Item is not { } i ? "Select a file" :
        $"{Path.GetFileName(i.Source)}\nSource: {i.Source}\nDestination: {i.Destination ?? "Unassigned"}\nSize: {i.Size?.ToString("N0") ?? "Unknown"} bytes\nType: {i.MediaType}\nAction: {i.Action}\nReason: {i.Reason}\nOrganization date: {i.DateAnalysis?.OrganizationDate}\nSelected source: {i.DateAnalysis?.Selected?.Source} / {i.DateAnalysis?.Selected?.TagName}\nTimezone certainty: {i.DateAnalysis?.Selected?.TimeZoneCertainty.ToString() ?? "Unknown"}\n" +
        string.Join("\n", i.Diagnostics.Select(d => $"{(d.IsError ? "Error" : "Warning")}: {d.Message}"));
    public string Dates => Selected?.Item is not { } i ? "Select a file" : i.DateAnalysis is not { } a ? "No date analysis" :
        $"Organization date: {a.OrganizationDate?.ToString("yyyy-MM-dd") ?? "None"}\n\n" +
        string.Join("\n\n", a.Candidates.Select(c => $"{(c.SelectionStatus == DateSelectionStatus.Selected ? "SELECTED — " : "")}{c.Source} / {c.TagName}\n{c.Date?.ToString("yyyy-MM-dd") ?? "Unknown date"} {c.Time?.ToString("HH:mm:ss.fffffff") ?? "Time unspecified"}\nOffset: {c.UtcOffset?.ToString() ?? "Unspecified"} · {c.TimeZoneCertainty}\n{c.SemanticKind} · {c.SelectionStatus} · {c.ReasonCode}\nRaw: {c.RawValue}"));
}
