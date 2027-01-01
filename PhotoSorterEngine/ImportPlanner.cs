using System.Collections.Immutable;
using System.IO.Abstractions;
using System.Text.RegularExpressions;
using PhotoSorterEngine.Interfaces;
using static PhotoSorterEngine.ImportFileOperations;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorterEngine;

public sealed class ImportPlanner(IFileSystem fs, IFileCreationDatetimeExtractor dates, IRenamer renamer, IFileIdentityProvider? identities = null)
{
    private readonly ImportFileOperations io = new(fs, identities);

    public ImportPlan Plan(ImportOptions options, IProgress<ImportProgress>? progress = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        io.ResetComparers();
        ValidatePattern(options.NamePattern);
        io.EnsureSafe(options.SourceDirectory, options.SourceDirectory);
        io.EnsureSafe(options.DestinationDirectory, options.DestinationDirectory);
        if (!fs.Directory.Exists(options.SourceDirectory)) throw new DirectoryNotFoundException(options.SourceDirectory);
        if (!fs.Directory.Exists(options.DestinationDirectory)) throw new DirectoryNotFoundException(options.DestinationDirectory);
        var diagnostics = new List<ImportDiagnostic>();
        var sourceRootIdentity = io.Identity(options.SourceDirectory);
        var destinationRootIdentity = io.Identity(options.DestinationDirectory);
        string Key(string path) => io.PathKey(options.DestinationDirectory, path);
        string SourceKey(string path) => io.PathKey(options.SourceDirectory, path);
        var paths = Discover(options, diagnostics, progress, token);
        var sources = paths.Select(Key).ToHashSet(StringComparer.Ordinal);
        var items = new List<ImportItem>(paths.Count);
        int ok = 0, skipped = 0, warnings = diagnostics.Count(d => !d.IsError), errors = diagnostics.Count(d => d.IsError);
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var id = items.Count + 1;
            var item = new ImportItem(id, path, null, null,
                IsVideo(Path.GetExtension(path)) && !Path.GetExtension(path).Equals(Insp, StringComparison.OrdinalIgnoreCase)
                    ? MediaType.Video : MediaType.Images,
                ImportAction.Error, ImportReason.PlanningError, null, null, null, null, [], []);
            try
            {
                io.EnsureSafe(options.SourceDirectory, path);
                item = item with { SourceSnapshot = io.Snapshot(path) };
                var a = dates.Extract(path, options.UseFileCreationDateIfNoExif);
                token.ThrowIfCancellationRequested();
                a = a with { Candidates = a.Candidates.ToImmutableArray(), Diagnostics = a.Diagnostics.ToImmutableArray(), Properties = a.Properties.ToImmutableArray() };
                item = item with { DateAnalysis = a, Diagnostics = a.Diagnostics.Select(d =>
                    new ImportDiagnostic(ImportPhase.Metadata, ImportDiagnosticCode.Metadata, d.Message, id, path, IsError: false)).ToImmutableArray() };
                if (a.Diagnostics.Any(d => d.Code == MediaDateDiagnosticCode.FileReadFailed))
                    item = Fail(item, ImportReason.FileReadFailed, ImportDiagnosticCode.FileReadFailed, "Could not read media file.");
                else if (a.OrganizationDate is not DateOnly day)
                    item = item with { Action = ImportAction.Skip, Reason = ImportReason.NoDate,
                        Diagnostics = item.Diagnostics.Add(new(ImportPhase.Metadata, ImportDiagnosticCode.NoDate, "No suitable date.", id, path, IsError: false)) };
                else
                {
                    var initial = Target(options, path, day);
                    item = item with { InitialDestination = initial, Destination = initial };
                    if (AlreadyInPlace(options, path, day))
                    {
                        io.EnsureSafe(options.DestinationDirectory, path);
                        item = item with { Destination = path, Action = ImportAction.AlreadyInPlace, Reason = ImportReason.AlreadyInPlace };
                    }
                    else
                    {
                        io.EnsureSafe(options.DestinationDirectory, initial);
                        item = item with { Action = options.Mode == ImportMode.Copy ? ImportAction.Copy : ImportAction.Move, Reason = ImportReason.Organize };
                    }
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                item = Fail(item, ex is InvalidImportPathException ? ImportReason.InvalidPath : ImportReason.PlanningError,
                    ex is InvalidImportPathException ? ImportDiagnosticCode.InvalidPath : ImportDiagnosticCode.PlanningFailed, ex.Message);
            }
            items.Add(item);
            Count(item, ref ok, ref skipped, ref warnings, ref errors);
            progress?.Report(new(ImportPhase.Metadata, paths.Count, paths.Count, items.Count, ok,
                skipped, warnings, errors, path));
        }

        // Existing sources are reserved even when they will move: no operation may overwrite them
        // or rely on their continued existence unless they are already in place.
        var stationary = items.Where(i => i.Action == ImportAction.AlreadyInPlace).Select(i => Key(i.Source)).ToHashSet(StringComparer.Ordinal);
        var reservations = new Dictionary<string, ImportItem>(StringComparer.Ordinal);
        var reservedDirectories = new HashSet<string>(StringComparer.Ordinal);
        var nextSuffix = new Dictionary<string, int>(StringComparer.Ordinal);
        var existingMedia = new ExistingMediaIndex(fs, io, renamer, options);
        var comparison = new MediaComparisonService(fs, io, dates);
        ok = skipped = 0;
        warnings = diagnostics.Count(d => !d.IsError); errors = diagnostics.Count(d => d.IsError);
        for (var index = 0; index < items.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[index];
            if (item.Action is ImportAction.Copy or ImportAction.Move)
            {
                try
                {
                    var initial = item.InitialDestination!;
                    var target = initial;
                    var sourceIdentity = item.SourceSnapshot?.Identity;
                    var initialAttributes = io.Attributes(initial);
                    var initialIdentity = initialAttributes is null ? null : io.Identity(initial);
                    if (sourceIdentity is not null && sourceIdentity == initialIdentity)
                    {
                        item = item with { Action = ImportAction.AlreadyInPlace, Reason = ImportReason.SameFile,
                            DestinationSnapshot = io.Snapshot(initial) };
                    }
                    else if (reservations.TryGetValue(Key(target), out var producer) &&
                        io.Identical(item.Source, producer.Source, token))
                    {
                        item = Duplicate(item, options, target, null, producer.Id);
                    }
                    else
                    {
                        MediaMatch? possible = null;
                        FileSnapshot? possibleSnapshot = null;
                        MediaMatch? confirmed = null;
                        FileSnapshot? matchSnapshot = null;
                        foreach (var candidate in existingMedia.Candidates(item, token)
                            .Prepend(initial).Distinct(StringComparer.Ordinal))
                        {
                            var key = Key(candidate);
                            if (reservations.ContainsKey(key) || sources.Contains(key) && !stationary.Contains(key) ||
                                io.Attributes(candidate) is not FileAttributes attrs || attrs.HasFlag(FileAttributes.Directory) ||
                                attrs.HasFlag(FileAttributes.ReparsePoint)) continue;
                            io.EnsureSafe(options.DestinationDirectory, candidate);
                            var snapshot = io.Snapshot(candidate);
                            if (sourceIdentity is not null && snapshot.Identity == sourceIdentity) continue;
                            var match = comparison.Compare(item.Source, candidate, item.DateAnalysis, token);
                            if (match is null) continue;
                            if (io.Snapshot(candidate) != snapshot || io.Snapshot(item.Source) != item.SourceSnapshot)
                                throw new IOException("Media changed during comparison; analyze again.");
                            if (match.Confirmed)
                            {
                                if (confirmed is null || (int)match.Kind < (int)confirmed.Kind)
                                { confirmed = match; matchSnapshot = snapshot; }
                                // Exact bytes are more informative (and may authorize Move duplicate removal).
                                if (match.Kind == MediaMatchKind.IdenticalFile) break;
                            }
                            else if (possible is null) { possible = match; possibleSnapshot = snapshot; }
                        }
                        if (confirmed is { } duplicate)
                        {
                            if (duplicate.Kind == MediaMatchKind.IdenticalFile)
                            {
                                if (options.Mode == ImportMode.Move && (sourceIdentity is null || matchSnapshot!.Identity is null))
                                    throw new IOException("Cannot establish that duplicate paths refer to distinct files; source preserved.");
                                item = Duplicate(item, options, duplicate.Path, matchSnapshot, null);
                            }
                            else
                            {
                                item = item with { Destination = duplicate.Path, DestinationSnapshot = matchSnapshot,
                                    Action = ImportAction.SkipVisualDuplicate, Reason = duplicate.Kind switch
                                    {
                                        MediaMatchKind.RotatedPixels => ImportReason.RotatedImage,
                                        MediaMatchKind.Reencoded when duplicate.RotationDegrees != 0 => ImportReason.RotatedImage,
                                        MediaMatchKind.Reencoded => ImportReason.ReencodedImage,
                                        _ => ImportReason.SameImage
                                    }, Match = duplicate, MatchSnapshot = matchSnapshot };
                            }
                            items[index] = item;
                            Count(item, ref ok, ref skipped, ref warnings, ref errors);
                            progress?.Report(new(ImportPhase.Planning, paths.Count, paths.Count, index + 1, ok, skipped, warnings, errors, item.Source));
                            continue;
                        }
                        if (possible is not null)
                        {
                            item = item with { Match = possible, MatchSnapshot = possibleSnapshot, Diagnostics = item.Diagnostics.Add(new(ImportPhase.Planning,
                                ImportDiagnosticCode.PossibleDuplicate, "Possible image match; keeping both files: " + possible.Path,
                                item.Id, item.Source, possible.Path, IsError: false)) };
                        }
                        bool Occupied(string p) => reservations.ContainsKey(Key(p)) || reservedDirectories.Contains(Key(p)) ||
                            sources.Contains(Key(p)) || io.Attributes(p) != null;
                        if (Occupied(target))
                        {
                            var suffix = nextSuffix.GetValueOrDefault(Key(initial), 1);
                            do
                            {
                                token.ThrowIfCancellationRequested();
                                target = Path.Combine(Path.GetDirectoryName(initial)!,
                                    Path.GetFileNameWithoutExtension(initial) + "_" + suffix++ + Path.GetExtension(initial));
                            } while (Occupied(target));
                            nextSuffix[Key(initial)] = suffix;
                            var existing = !sources.Contains(Key(initial)) || stationary.Contains(Key(initial));
                            var conflict = existing && initialAttributes is FileAttributes attributes
                                ? new ConflictSnapshot(initial, attributes.HasFlag(FileAttributes.Directory),
                                    attributes.HasFlag(FileAttributes.Directory) ? null : io.Snapshot(initial), initialIdentity)
                                : null;
                            item = item with { Destination = target, Reason = ImportReason.NameConflictResolved, ExistingConflict = conflict };
                        }
                        io.EnsureSafe(options.DestinationDirectory, target);
                        var dir = Path.GetDirectoryName(target)!;
                        while (io.Within(options.DestinationDirectory, dir))
                        {
                            if (reservations.ContainsKey(Key(dir)) || (io.Attributes(dir) is FileAttributes da && !da.HasFlag(FileAttributes.Directory)))
                                throw new IOException("Destination parent is occupied: " + dir);
                            reservedDirectories.Add(Key(dir));
                            if (string.Equals(dir, options.DestinationDirectory, StringComparison.Ordinal)) break;
                            dir = Path.GetDirectoryName(dir)!;
                        }
                        reservations.Add(Key(target), item);
                    }
                }
                catch (Exception ex) when (Recoverable(ex))
                {
                    item = Fail(item, ImportReason.PlanningError, ImportDiagnosticCode.PlanningFailed, ex.Message);
                }
                items[index] = item;
            }
            Count(item, ref ok, ref skipped, ref warnings, ref errors);
            progress?.Report(new(ImportPhase.Planning, paths.Count, paths.Count, index + 1, ok, skipped, warnings, errors, item.Source));
        }

        var protectedPaths = items.Select(i => i.Destination).OfType<string>().Concat(paths).Select(Key).ToHashSet(StringComparer.Ordinal);
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var extensions = options.SidecarExtensions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sidecarDirectories = new Dictionary<string, ILookup<string, string>>(StringComparer.Ordinal);
        var associatedMedia = items.ToLookup(i => SourceKey(Path.Combine(Path.GetDirectoryName(i.Source)!, Path.GetFileNameWithoutExtension(i.Source))), StringComparer.Ordinal);
        for (var index = 0; index < items.Count && options.Mode == ImportMode.Move && extensions.Count > 0; index++)
        {
            token.ThrowIfCancellationRequested();
            var item = items[index];
            if (item.Action != ImportAction.Move) continue;
            try
            {
                var directory = Path.GetDirectoryName(item.Source)!;
                var associated = associatedMedia[SourceKey(Path.Combine(directory, Path.GetFileNameWithoutExtension(item.Source)))].ToArray();
                // Shared sidecars remain until every associated media item has successfully moved.
                // If any associated media remains at source, the shared sidecar is preserved.
                if (associated.Any(i => i.Action != ImportAction.Move) || associated[^1].Id != item.Id) continue;
                var requiredMoves = associated.Where(i => i.Id != item.Id).Select(i => i.Id).ToImmutableArray();
                if (!sidecarDirectories.TryGetValue(directory, out var siblings))
                {
                    siblings = fs.Directory.EnumerateFiles(directory)
                        .Where(p => extensions.Contains(Path.GetExtension(p)))
                        .Order(StringComparer.Ordinal).ToLookup(p => Path.GetFileNameWithoutExtension(p), io.ComparerFor(directory));
                    sidecarDirectories.Add(directory, siblings);
                }
                var sidecars = ImmutableArray.CreateBuilder<SidecarPlan>();
                foreach (var path in siblings[Path.GetFileNameWithoutExtension(item.Source)])
                {
                    token.ThrowIfCancellationRequested();
                    if (protectedPaths.Contains(Key(path)) || MediaTypeExtensions.All.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || assigned.Contains(path)) continue;
                    io.EnsureSafe(options.SourceDirectory, path);
                    sidecars.Add(new(path, io.Snapshot(path), requiredMoves));
                }
                foreach (var sidecar in sidecars) assigned.Add(sidecar.Path);
                items[index] = item with { Sidecars = sidecars.ToImmutable() };
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                items[index] = Fail(item, ImportReason.PlanningError, ImportDiagnosticCode.PlanningFailed, ex.Message);
            }
        }
        token.ThrowIfCancellationRequested();
        // Final progress includes any errors found while planning sidecars.
        if (progress is not null)
        {
            ok = skipped = 0; warnings = diagnostics.Count(d => !d.IsError); errors = diagnostics.Count(d => d.IsError);
            foreach (var item in items) Count(item, ref ok, ref skipped, ref warnings, ref errors);
            progress.Report(new(ImportPhase.Planning, paths.Count, paths.Count, paths.Count, ok, skipped, warnings, errors, null));
        }
        return new ImportPlan(options, items, diagnostics, sourceRootIdentity, destinationRootIdentity, Key);
    }

    private List<string> Discover(ImportOptions options, List<ImportDiagnostic> diagnostics,
        IProgress<ImportProgress>? progress, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(options.SourceDirectory);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var visitedDirectories = new HashSet<string>(StringComparer.Ordinal);
        var extensions = GetFileExtensions(options.MediaType).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sourceIdentity = io.Identity(options.SourceDirectory);
        var targetIdentity = io.Identity(options.DestinationDirectory);
        bool sameRoot = options.SourceDirectory == options.DestinationDirectory ||
            (sourceIdentity is not null && sourceIdentity == targetIdentity);
        bool nested = !sameRoot && io.Within(options.SourceDirectory, options.DestinationDirectory);
        while (pending.TryPop(out var dir))
        {
            token.ThrowIfCancellationRequested();
            if (!sameRoot && (nested && io.Within(options.DestinationDirectory, dir) ||
                targetIdentity is not null && targetIdentity == io.Identity(dir))) continue;
            try
            {
                io.EnsureSafe(options.SourceDirectory, dir);
                if (io.Identity(dir) is string identity && !visitedDirectories.Add(identity))
                {
                    diagnostics.Add(new(ImportPhase.Discovery, ImportDiagnosticCode.InvalidPath, "Repeated physical directory skipped.", Source: dir, IsError: false));
                    continue;
                }
                foreach (var path in fs.Directory.EnumerateFileSystemEntries(dir))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var attrs = io.Attributes(path);
                        if (attrs is null) throw new FileNotFoundException("Entry disappeared.", path);
                        if (attrs.Value.HasFlag(FileAttributes.ReparsePoint))
                        {
                            diagnostics.Add(new(ImportPhase.Discovery, ImportDiagnosticCode.InvalidPath, "Link skipped.", Source: path, IsError: false));
                            if (!attrs.Value.HasFlag(FileAttributes.Directory) && extensions.Contains(Path.GetExtension(path))) paths.Add(path);
                            continue;
                        }
                        if (attrs.Value.HasFlag(FileAttributes.Directory)) pending.Push(path);
                        else if (extensions.Contains(Path.GetExtension(path))) paths.Add(path);
                    }
                    catch (Exception ex) when (Recoverable(ex))
                    {
                        if (extensions.Contains(Path.GetExtension(path))) paths.Add(path);
                        diagnostics.Add(new(ImportPhase.Discovery, ImportDiagnosticCode.DiscoveryFailed, ex.Message, Source: path));
                    }
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                diagnostics.Add(new(ImportPhase.Discovery, ImportDiagnosticCode.DiscoveryFailed, ex.Message, Source: dir));
            }
            progress?.Report(new(ImportPhase.Discovery, paths.Count, null, 0, 0, 0,
                diagnostics.Count(d => !d.IsError), diagnostics.Count(d => d.IsError), dir));
        }
        return paths.Order(StringComparer.Ordinal).ToList();
    }

    private static void ValidatePattern(string pattern)
    {
        var normalized = pattern.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') ||
            normalized.Split('/').Any(s => s == ".." ||
                (OperatingSystem.IsWindows() && s.Length > 0 && (s.EndsWith('.') || s.EndsWith(' ')))))
            throw new ArgumentException("Folder pattern must be relative and cannot contain parent traversal.");
    }

    private string Target(ImportOptions options, string source, DateOnly day)
    {
        var pattern = string.Join(Path.DirectorySeparatorChar,
            options.NamePattern.Replace("%Comment%", "", StringComparison.OrdinalIgnoreCase)
                .Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));
        ValidatePattern(pattern);
        return Path.GetFullPath(renamer.Rename(source, day.ToDateTime(TimeOnly.MinValue), options.DestinationDirectory, pattern, System.Globalization.CultureInfo.GetCultureInfo(options.CultureName)));
    }

    private static void Count(ImportItem item, ref int ok, ref int skipped, ref int warnings, ref int errors)
    {
        if (item.Action is ImportAction.Copy or ImportAction.Move or ImportAction.RemoveDuplicateSource) ok++;
        else if (item.Action != ImportAction.Error) skipped++;
        warnings += item.Diagnostics.Count(d => !d.IsError);
        errors += item.Diagnostics.Count(d => d.IsError);
    }

    private bool AlreadyInPlace(ImportOptions options, string source, DateOnly day)
    {
        if (!io.Within(options.DestinationDirectory, source)) return false;
        foreach (var offset in new[] { 0, -1, 1 })
        {
            var number = day.DayNumber + offset;
            if (number < DateOnly.MinValue.DayNumber || number > DateOnly.MaxValue.DayNumber) continue;
            var pattern = renamer.Rename(source, DateOnly.FromDayNumber(number).ToDateTime(TimeOnly.MinValue),
                options.DestinationDirectory, options.NamePattern, System.Globalization.CultureInfo.GetCultureInfo(options.CultureName));
            var expected = RelativeDirectory(options.DestinationDirectory, Path.GetDirectoryName(Path.GetFullPath(pattern))!).Split(Path.DirectorySeparatorChar);
            var actual = RelativeDirectory(options.DestinationDirectory, Path.GetDirectoryName(source)!).Split(Path.DirectorySeparatorChar);
            if (expected.Length != actual.Length) continue;
            var parent = options.DestinationDirectory;
            bool matches = true;
            for (int i = 0; i < expected.Length; i++)
            {
                var parts = Regex.Split(expected[i], "%Comment%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                var expression = "\\A" + string.Join(".*", parts.Select(Regex.Escape)) + "\\z";
                if (!Regex.IsMatch(actual[i], expression, RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking |
                    (io.ComparerFor(parent) == StringComparer.OrdinalIgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None)))
                { matches = false; break; }
                parent = Path.Combine(parent, actual[i]);
            }
            if (matches) return true;
        }
        return false;
    }

    private static string RelativeDirectory(string root, string path) =>
        path.Length == root.Length ? "." : path[root.Length..].TrimStart(Path.DirectorySeparatorChar);

    private static ImportItem Duplicate(ImportItem item, ImportOptions options, string target, FileSnapshot? snapshot, int? dependency) =>
        item with { Destination = target, DestinationSnapshot = snapshot, DependsOn = dependency,
            Action = options.Mode == ImportMode.Copy ? ImportAction.SkipIdentical : ImportAction.RemoveDuplicateSource,
            Reason = ImportReason.IdenticalContent, Match = new(target, MediaMatchKind.IdenticalFile), MatchSnapshot = snapshot };

    private static ImportItem Fail(ImportItem item, ImportReason reason, ImportDiagnosticCode code, string message) =>
        item with { Action = ImportAction.Error, Reason = reason, Destination = null,
            Diagnostics = item.Diagnostics.Add(new(ImportPhase.Planning, code, message, item.Id, item.Source, item.InitialDestination)) };
}
