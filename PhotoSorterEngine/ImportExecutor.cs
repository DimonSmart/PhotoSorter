using System.Collections.Immutable;
using System.Buffers;
using System.IO.Abstractions;
using static PhotoSorterEngine.ImportFileOperations;

namespace PhotoSorterEngine;

public sealed class ImportExecutor(IFileSystem fs, IFileIdentityProvider? identities = null)
{
    private readonly ImportFileOperations io = new(fs, identities);
    private sealed class StaleException(string message) : IOException(message);

    public ImportResult Execute(ImportPlan plan, IProgress<ImportProgress>? progress = null, CancellationToken token = default)
    {
        io.ResetComparers();
        var results = new List<ImportItemResult>();
        var byId = new Dictionary<int, ImportItemResult>();
        int successful = 0, skipped = 0, warnings = 0, errors = 0;
        foreach (var item in plan.Items)
        {
            if (!token.IsCancellationRequested)
                progress?.Report(new(ImportPhase.Execution, plan.Items.Length, plan.Items.Length, results.Count,
                    successful, skipped, warnings, errors, item.Source));
            var result = token.IsCancellationRequested
                ? Result(item, ImportStatus.Cancelled)
                : ExecuteItem(plan, item, byId, token);
            results.Add(result);
            byId.Add(item.Id, result);
            if (result.Status is ImportStatus.Copied or ImportStatus.Moved or ImportStatus.DuplicateRemoved) successful++;
            else if (result.Status is ImportStatus.Error or ImportStatus.RequiresReplanning or ImportStatus.PartialSuccess) errors++;
            else if (result.Status != ImportStatus.Cancelled) skipped++;
            warnings += result.Diagnostics.Count(d => !d.IsError);
            progress?.Report(new(ImportPhase.Execution, plan.Items.Length, plan.Items.Length, results.Count,
                successful, skipped, warnings, errors, item.Source));
        }
        return new(plan.Id, token.IsCancellationRequested || results.Any(r => r.Status == ImportStatus.Cancelled), results,
            plan.Diagnostics.Where(d => d.ItemId is null));
    }

    private ImportItemResult ExecuteItem(ImportPlan plan, ImportItem item,
        Dictionary<int, ImportItemResult> results, CancellationToken token)
    {
        if (item.Action == ImportAction.Error) return Result(item, ImportStatus.Error);
        if (item.Action == ImportAction.Skip) return Result(item, ImportStatus.Skipped);
        var options = plan.Options;
        var sourceRemoved = false;
        var published = false;
        var sidecars = ImmutableArray.CreateBuilder<SidecarResult>();
        try
        {
            token.ThrowIfCancellationRequested();
            var target = item.Destination!;
            CheckRoots(plan);
            io.EnsureSafe(options.SourceDirectory, item.Source);
            io.EnsureSafe(options.DestinationDirectory, target);
            CheckSnapshot(item.Source, item.SourceSnapshot);
            if (item.Action == ImportAction.AlreadyInPlace)
            {
                if (item.Reason == ImportReason.SameFile)
                {
                    CheckSnapshot(target, item.DestinationSnapshot);
                    if (io.Identity(item.Source) is not string sourceId || sourceId != io.Identity(target))
                        throw new StaleException("Paths no longer refer to the same file.");
                }
                return Result(item, ImportStatus.AlreadyInPlace);
            }
            if (string.Equals(item.Source, target, StringComparison.Ordinal))
                throw new StaleException("Source and destination are the same path.");
            if (item.ExistingConflict is { } conflict)
            {
                if (io.Attributes(conflict.Path) is not FileAttributes attributes ||
                    attributes.HasFlag(FileAttributes.Directory) != conflict.IsDirectory ||
                    conflict.Identity is not null && conflict.Identity != io.Identity(conflict.Path))
                    throw new StaleException("Original name conflict changed: " + conflict.Path);
                if (conflict.File is not null) CheckSnapshot(conflict.Path, conflict.File);
            }

            if (item.Action == ImportAction.SkipVisualDuplicate)
            {
                CheckSnapshot(target, item.DestinationSnapshot);
                var comparison = new MediaComparisonService(fs, io, new FileCreationDatetimeExtractor(fs));
                var match = comparison.Compare(item.Source, target, item.DateAnalysis, token);
                if (match is null || !match.Confirmed || match.Kind != item.Match?.Kind)
                    throw new StaleException("Visual duplicate no longer matches.");
                CheckSnapshot(item.Source, item.SourceSnapshot);
                CheckSnapshot(target, item.DestinationSnapshot);
                // Even in Move mode a visual match never authorizes removing the source.
                return Result(item, ImportStatus.SkippedVisualDuplicate);
            }

            if (item.Action is ImportAction.SkipIdentical or ImportAction.RemoveDuplicateSource)
            {
                if (item.DependsOn is int id)
                {
                    if (!results.TryGetValue(id, out var previous) || previous.Status is not (ImportStatus.Copied or ImportStatus.Moved))
                        throw new StaleException("Required operation did not succeed.");
                }
                else CheckSnapshot(target, item.DestinationSnapshot);
                if (item.Action == ImportAction.SkipIdentical)
                {
                    if (!fs.File.Exists(target) || !io.Identical(item.Source, target, token))
                        throw new StaleException("Duplicate content no longer matches.");
                    return Result(item, ImportStatus.SkippedIdentical);
                }
                ConfirmAndRemoveSource(plan, item, target, token);
                sourceRemoved = true;
                return Result(item, ImportStatus.DuplicateRemoved, sourceRemoved: true);
            }

            foreach (var sidecar in item.Sidecars)
            {
                io.EnsureSafe(options.SourceDirectory, sidecar.Path);
                CheckSnapshot(sidecar.Path, sidecar.Snapshot);
            }
            if (io.Attributes(target) != null) throw new StaleException("Destination is no longer free.");
            var directory = Path.GetDirectoryName(target)!;
            CheckRoots(plan);
            fs.Directory.CreateDirectory(directory);
            io.EnsureSafe(options.DestinationDirectory, target);
            // Stage on destination volume, compare bytes, publish without replacement, then remove source.
            var temp = Path.Combine(directory, ".photosorter-" + Guid.NewGuid().ToString("N") + ".tmp");
            var ownsTemp = false;
            try
            {
                using (var input = fs.File.Open(item.Source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var output = fs.File.Open(temp, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    Options = FileOptions.WriteThrough, BufferSize = 128 * 1024
                }))
                {
                    ownsTemp = true;
                    var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
                    try
                    {
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, n);
                        }
                        output.Flush();
                    }
                    finally { ArrayPool<byte>.Shared.Return(buffer); }
                }
                CheckSnapshot(item.Source, item.SourceSnapshot);
                if (!io.Identical(item.Source, temp, token)) throw new StaleException("Copied data did not match source.");
                if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) fs.File.SetCreationTimeUtc(temp, item.SourceSnapshot!.CreationUtc);
                fs.File.SetLastWriteTimeUtc(temp, item.SourceSnapshot!.LastWriteUtc);
                token.ThrowIfCancellationRequested();
                io.EnsureSafe(options.DestinationDirectory, target);
                if (io.Attributes(target) != null) throw new StaleException("Destination appeared during copy.");
                CheckRoots(plan);
                fs.File.Move(temp, target, overwrite: false);
                ownsTemp = false;
                published = true;
            }
            finally
            {
                if (ownsTemp) fs.File.Delete(temp);
            }
            if (item.Action == ImportAction.Copy) return Result(item, ImportStatus.Copied, published: true);

            ConfirmAndRemoveSource(plan, item, target, token);
            sourceRemoved = true;
            foreach (var sidecar in item.Sidecars)
            {
                if (token.IsCancellationRequested) break;
                try
                {
                    if (sidecar.RequiredMoves.Any(id => !results.TryGetValue(id, out var prerequisite) || prerequisite.Status != ImportStatus.Moved))
                        throw new StaleException("Shared sidecar retained because an associated move did not succeed.");
                    CheckRoots(plan);
                    io.EnsureSafe(options.SourceDirectory, sidecar.Path);
                    CheckSnapshot(sidecar.Path, sidecar.Snapshot);
                    fs.File.Delete(sidecar.Path);
                    sidecars.Add(new(sidecar.Path, true, null));
                }
                catch (Exception ex) when (Recoverable(ex))
                {
                    sidecars.Add(new(sidecar.Path, false, Diagnostic(item, ImportDiagnosticCode.SidecarFailed, ex.Message)));
                }
            }
            var partial = sidecars.Count != item.Sidecars.Length || sidecars.Any(s => !s.Deleted);
            return Result(item, partial ? ImportStatus.PartialSuccess : ImportStatus.Moved, true, true, sidecars.ToImmutable());
        }
        catch (OperationCanceledException)
        {
            return Result(item, published || sourceRemoved ? ImportStatus.PartialSuccess : ImportStatus.Cancelled,
                sourceRemoved, published, sidecars.ToImmutable(), Diagnostic(item, ImportDiagnosticCode.Cancelled, "Cancelled."));
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            var stale = ex is StaleException or InvalidImportPathException || (!published && item.Destination != null &&
                (item.Action is ImportAction.Copy or ImportAction.Move) && (fs.File.Exists(item.Destination) || fs.Directory.Exists(item.Destination)));
            return Result(item, published || sourceRemoved ? ImportStatus.PartialSuccess : stale ? ImportStatus.RequiresReplanning : ImportStatus.Error,
                sourceRemoved, published, sidecars.ToImmutable(),
                Diagnostic(item, stale ? ImportDiagnosticCode.StalePlan : ImportDiagnosticCode.ExecutionFailed, ex.Message));
        }
    }

    private void ConfirmAndRemoveSource(ImportPlan plan, ImportItem item, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        io.EnsureSafe(plan.Options.SourceDirectory, item.Source);
        io.EnsureSafe(plan.Options.DestinationDirectory, target);
        CheckSnapshot(item.Source, item.SourceSnapshot);
        var targetSnapshot = io.Snapshot(target);
        // Keep both streams open through verification and deletion. Windows sharing prevents
        // changes to the destination while its data is used as proof. Unix shares are advisory.
        using var source = fs.File.Open(item.Source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var destination = fs.File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Identical(source, destination, token)) throw new StaleException("Destination content no longer matches source.");
        token.ThrowIfCancellationRequested();
        CheckRoots(plan);
        io.EnsureSafe(plan.Options.SourceDirectory, item.Source);
        io.EnsureSafe(plan.Options.DestinationDirectory, target);
        CheckSnapshot(item.Source, item.SourceSnapshot);
        CheckSnapshot(target, targetSnapshot);
        EnsureDistinct(item.Source, target);
        fs.File.Delete(item.Source);
    }

    private void CheckRoots(ImportPlan plan)
    {
        var options = plan.Options;
        if (!fs.Directory.Exists(options.SourceDirectory) || !fs.Directory.Exists(options.DestinationDirectory) ||
            plan.SourceRootIdentity is not null && plan.SourceRootIdentity != io.Identity(options.SourceDirectory) ||
            plan.DestinationRootIdentity is not null && plan.DestinationRootIdentity != io.Identity(options.DestinationDirectory))
            throw new StaleException("Selected source or destination root changed.");
        io.EnsureSafe(options.SourceDirectory, options.SourceDirectory);
        io.EnsureSafe(options.DestinationDirectory, options.DestinationDirectory);
    }

    private void EnsureDistinct(string source, string target)
    {
        var left = io.Identity(source);
        var right = io.Identity(target);
        if (left is null || right is null || left == right)
            throw new StaleException("Cannot prove source and destination are distinct files; source preserved.");
    }

    private void CheckSnapshot(string path, FileSnapshot? expected)
    {
        if (expected is null || !fs.File.Exists(path) || io.Snapshot(path) != expected)
            throw new StaleException("File changed since planning: " + path);
    }
    private static ImportDiagnostic Diagnostic(ImportItem item, ImportDiagnosticCode code, string message) =>
        new(ImportPhase.Execution, code, message, item.Id, item.Source, item.Destination);
    private static ImportItemResult Result(ImportItem item, ImportStatus status, bool sourceRemoved = false,
        bool published = false, ImmutableArray<SidecarResult> sidecars = default, ImportDiagnostic? diagnostic = null)
    {
        if (sidecars.IsDefault) sidecars = [];
        var completed = sidecars.Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
        sidecars = sidecars.AddRange(item.Sidecars.Where(s => !completed.Contains(s.Path)).Select(s => new SidecarResult(s.Path, false, null)));
        var diagnostics = item.Diagnostics.AddRange(sidecars.Select(s => s.Diagnostic).OfType<ImportDiagnostic>());
        if (diagnostic is not null) diagnostics = diagnostics.Add(diagnostic);
        return new(item.Id, item.Action, status, item.Source,
            published || status is ImportStatus.AlreadyInPlace or ImportStatus.SkippedIdentical or ImportStatus.DuplicateRemoved or ImportStatus.SkippedVisualDuplicate ? item.Destination : null,
            sourceRemoved, sidecars, diagnostics);
    }
}
