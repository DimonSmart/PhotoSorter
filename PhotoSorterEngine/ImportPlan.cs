using System.Collections.Immutable;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorterEngine;

public enum ImportMode { Copy, Move }
public enum ImportAction { Copy, Move, AlreadyInPlace, SkipIdentical, RemoveDuplicateSource, Skip, Error, SkipVisualDuplicate }
public enum ImportReason { Organize, AlreadyInPlace, NameConflictResolved, IdenticalContent, SameFile, NoDate, FileReadFailed, InvalidPath, PlanningError, SameImage, RotatedImage, ReencodedImage }
public enum ImportPhase { Discovery, Metadata, Planning, Execution }
public enum ImportStatus { Copied, Moved, AlreadyInPlace, SkippedIdentical, DuplicateRemoved, Skipped, RequiresReplanning, Error, PartialSuccess, Cancelled, SkippedVisualDuplicate }
public enum ImportDiagnosticCode { DiscoveryFailed, InvalidPath, FileReadFailed, NoDate, Metadata, PlanningFailed, StalePlan, ExecutionFailed, SidecarFailed, Cancelled, PossibleDuplicate }

public sealed class ImportOptions
{
    public string SourceDirectory { get; }
    public string DestinationDirectory { get; }
    public ImportMode Mode { get; }
    public string NamePattern { get; }
    public string CultureName { get; }
    public bool UseFileCreationDateIfNoExif { get; }
    public ImmutableArray<string> SidecarExtensions { get; }
    public MediaType MediaType { get; }
    public ImportOptions(string sourceDirectory, string destinationDirectory, ImportMode mode, string namePattern,
        bool useFileCreationDateIfNoExif, IEnumerable<string>? sidecarExtensions = null, MediaType mediaType = MediaType.All, string? cultureName = null)
    {
        SourceDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sourceDirectory));
        DestinationDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        Mode = Enum.IsDefined(mode) ? mode : throw new ArgumentOutOfRangeException(nameof(mode));
        NamePattern = namePattern ?? throw new ArgumentNullException(nameof(namePattern));
        CultureName = System.Globalization.CultureInfo.GetCultureInfo(cultureName ?? System.Globalization.CultureInfo.CurrentCulture.Name).Name;
        UseFileCreationDateIfNoExif = useFileCreationDateIfNoExif;
        SidecarExtensions = (sidecarExtensions ?? []).Select(e => e.Trim().TrimStart('.'))
            .Where(e => e.Length > 0).Select(e => "." + e.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToImmutableArray();
        if (SidecarExtensions.Any(e => e.Contains('/') || e.Contains('\\') || e.Contains(':')))
            throw new ArgumentException("Invalid sidecar extension.", nameof(sidecarExtensions));
        _ = GetFileExtensions(mediaType);
        MediaType = mediaType;
    }
    public bool Matches(ImportOptions other) =>
        SourceDirectory == other.SourceDirectory && DestinationDirectory == other.DestinationDirectory &&
        Mode == other.Mode && NamePattern == other.NamePattern && CultureName == other.CultureName &&
        UseFileCreationDateIfNoExif == other.UseFileCreationDateIfNoExif &&
        MediaType == other.MediaType && SidecarExtensions.SequenceEqual(other.SidecarExtensions);
}

public sealed record FileSnapshot(long Length, DateTime LastWriteUtc, DateTime CreationUtc, string? Identity = null, string? ChangeStamp = null);
public sealed record ImportDiagnostic(ImportPhase Phase, ImportDiagnosticCode Code, string Message,
    int? ItemId = null, string? Source = null, string? Destination = null, bool IsError = true);
public sealed record ConflictSnapshot(string Path, bool IsDirectory, FileSnapshot? File, string? Identity);
public sealed record SidecarPlan(string Path, FileSnapshot Snapshot, ImmutableArray<int> RequiredMoves);
public sealed record ImportItem(int Id, string Source, string? InitialDestination, string? Destination,
    MediaType MediaType, ImportAction Action, ImportReason Reason, MediaDateAnalysis? DateAnalysis,
    FileSnapshot? SourceSnapshot, FileSnapshot? DestinationSnapshot, int? DependsOn,
    ImmutableArray<SidecarPlan> Sidecars, ImmutableArray<ImportDiagnostic> Diagnostics)
{
    public MediaMatch? Match { get; init; }
    public FileSnapshot? MatchSnapshot { get; init; }
    public ConflictSnapshot? ExistingConflict { get; init; }
    public long? Size => SourceSnapshot?.Length;
    public bool NameConflictResolved => Reason == ImportReason.NameConflictResolved;
}

public sealed class ImportPlan
{
    public Guid Id { get; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public ImportOptions Options { get; }
    public ImmutableArray<ImportItem> Items { get; }
    internal string? SourceRootIdentity { get; }
    internal string? DestinationRootIdentity { get; }
    public ImmutableArray<ImportDiagnostic> Diagnostics { get; }
    public ImmutableDictionary<ImportAction, int> Statistics { get; }
    public ImmutableDictionary<string, int> DestinationFolders { get; }
    public ImmutableDictionary<int, string> DestinationFolderKeys { get; }
    internal ImportPlan(ImportOptions options, IEnumerable<ImportItem> items, IEnumerable<ImportDiagnostic> diagnostics,
        string? sourceRootIdentity, string? destinationRootIdentity, Func<string, string> destinationKey)
    {
        Options = options;
        SourceRootIdentity = sourceRootIdentity;
        DestinationRootIdentity = destinationRootIdentity;
        Items = items.ToImmutableArray();
        Diagnostics = diagnostics.Concat(Items.SelectMany(i => i.Diagnostics)).ToImmutableArray();
        Statistics = Items.GroupBy(i => i.Action).ToImmutableDictionary(g => g.Key, g => g.Count());
        var folderGroups = Items.Where(i => i.Destination != null)
            .GroupBy(i => destinationKey(Path.GetDirectoryName(i.Destination!)!)).ToArray();
        DestinationFolders = folderGroups.ToImmutableDictionary(g => Path.GetDirectoryName(g.First().Destination!)!, g => g.Count());
        DestinationFolderKeys = folderGroups.SelectMany(g => g.Select(i => (i.Id, g.Key)))
            .ToImmutableDictionary(i => i.Id, i => i.Key);
    }
    public bool IsCurrent(ImportOptions options) => Options.Matches(options);
}
public sealed record ImportProgress(ImportPhase Phase, int Discovered, int? Total, int Processed,
    int Successful, int Skipped, int Warnings, int Errors, string? CurrentFile);
public sealed record SidecarResult(string Path, bool Deleted, ImportDiagnostic? Diagnostic);
public sealed record ImportItemResult(int Id, ImportAction PlannedAction, ImportStatus Status,
    string Source, string? Destination, bool SourceRemoved, ImmutableArray<SidecarResult> Sidecars,
    ImmutableArray<ImportDiagnostic> Diagnostics);
public sealed class ImportResult
{
    public Guid PlanId { get; }
    public bool Cancelled { get; }
    public ImmutableArray<ImportItemResult> Items { get; }
    public ImmutableDictionary<ImportStatus, int> Statistics { get; }
    public ImmutableArray<ImportDiagnostic> Diagnostics { get; }
    internal ImportResult(Guid planId, bool cancelled, IEnumerable<ImportItemResult> items, IEnumerable<ImportDiagnostic> globalDiagnostics)
    {
        PlanId = planId; Cancelled = cancelled; Items = items.ToImmutableArray();
        Diagnostics = globalDiagnostics.Concat(Items.SelectMany(i => i.Diagnostics)).ToImmutableArray();
        Statistics = Items.GroupBy(i => i.Status).ToImmutableDictionary(g => g.Key, g => g.Count());
    }
}
