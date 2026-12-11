using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PhotoSorterEngine;

namespace PhotoSorter.CLI;

internal sealed class ConsoleHostedService(ILogger<ConsoleHostedService> logger,
    IHostApplicationLifetime lifetime, IOptions<PhotoSorterSettings> settings,
    ImportPlanner planner, ImportExecutor executor) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Environment.ExitCode = 130; // Default if host shutdown interrupts the operation before it returns.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        try { Environment.ExitCode = Run(cancellation.Token); }
        catch (OperationCanceledException) { Environment.ExitCode = 130; logger.LogWarning("Cancelled."); }
        catch (Exception ex) { Environment.ExitCode = 1; logger.LogError(ex, "Import failed."); }
        finally { lifetime.StopApplication(); }
        return Task.CompletedTask;
    }

    private int Run(CancellationToken token)
    {
        var s = settings.Value;
        if (s.Action == PhotoSorterActions.Help)
        {
            logger.LogInformation("""
                PhotoSorter CLI — use --PhotoSorter:Key=Value
                Action: Help, TestOnly (read-only complete plan), Sort (plan and execute).
                SourceDirectory, DestinationDirectory: existing folders.
                NamePattern: e.g. %YYYY%/%MM%/%Comment%%dd%.
                UseCopyInsteadOfMove: true for Copy, false for Move.
                UseFileCreationDateIfNoExif: enable filesystem creation date fallback.
                ComplimentaryFileExtensionsToDelete: configured sibling extensions (Move only).
                DateDiagnostics: true to list every date candidate, reason and diagnostic.
                Exit codes: 0 success (including rule-based skips), 1 error, 2 requires replanning, 130 cancelled.
                """);
            return 0;
        }
        if (!Enum.IsDefined(s.Action)) throw new ArgumentException("Unknown action.");
        if (string.IsNullOrWhiteSpace(s.SourceDirectory) || string.IsNullOrWhiteSpace(s.DestinationDirectory) ||
            string.IsNullOrWhiteSpace(s.NamePattern)) throw new ArgumentException("Source, destination and pattern are required.");
        var options = new ImportOptions(s.SourceDirectory, s.DestinationDirectory,
            s.UseCopyInsteadOfMove ? ImportMode.Copy : ImportMode.Move, s.NamePattern,
            s.UseFileCreationDateIfNoExif, s.ComplimentaryFileExtensionsToDelete);
        var progress = new InlineProgress<ImportProgress>(p =>
        {
            if (p.Total is null || p.Processed == 1 || p.Processed % 50 == 0 || p.Processed == p.Total)
                logger.LogInformation("{Phase}: {Processed}/{Total}, discovered {Discovered}, {File}",
                    p.Phase, p.Processed, p.Total, p.Discovered, p.CurrentFile);
        });
        var plan = planner.Plan(options, progress, token);
        logger.LogInformation("Plan {Id}: {Mode}, {Count} files", plan.Id, options.Mode, plan.Items.Length);
        foreach (var item in plan.Items)
        {
            if (s.Action == PhotoSorterActions.TestOnly || s.DateDiagnostics)
            {
                var a = item.DateAnalysis;
                logger.LogInformation("Plan #{Id} {Action}/{Reason}: {Source} -> {Destination}; initial={Initial}; {Date}; {SourceKind}/{Tag}; {Certainty}; {SelectionReason}",
                    item.Id, item.Action, item.Reason, item.Source, item.Destination, item.InitialDestination,
                    a?.OrganizationDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    a?.Selected?.Source, a?.Selected?.TagName, a?.Selected?.TimeZoneCertainty, a?.Selected?.ReasonCode);
                foreach (var sidecar in item.Sidecars)
                    logger.LogInformation("Plan #{Id}: delete sidecar {Path}", item.Id, sidecar.Path);
                if (s.DateDiagnostics && a is not null)
                {
                    logger.LogInformation("{File}: IPTC checksum: {Checksum}", item.Source, a.IptcChecksum);
                    foreach (var diagnostic in a.Diagnostics)
                        logger.LogWarning("{File}: {DateDiagnostic}: {Message}", item.Source, diagnostic.Code, diagnostic.Message);
                    foreach (var c in a.Candidates)
                        logger.LogInformation("{File}: #{Id} {Source}/{Tag} raw={Raw}; date={Date} time={Time} offset={Offset}; {Certainty}; {Kind}; {Status}; {Reason}",
                            item.Source, c.Id, c.Source, c.TagName, c.RawValue, c.Date, c.Time, c.UtcOffset, c.TimeZoneCertainty,
                            c.SemanticKind, c.SelectionStatus, c.ReasonCode);
                }
            }
        }
        foreach (var d in plan.Diagnostics) LogDiagnostic(d);
        if (s.Action == PhotoSorterActions.TestOnly)
            foreach (var folder in plan.DestinationFolders.OrderBy(p => p.Key, StringComparer.Ordinal))
                logger.LogInformation("Plan folder {Folder}: {Count}", folder.Key, folder.Value);
        foreach (var pair in plan.Statistics.OrderBy(p => p.Key))
            logger.LogInformation("Plan {Action}: {Count}", pair.Key, pair.Value);
        if (s.Action == PhotoSorterActions.TestOnly) return plan.Diagnostics.Any(d => d.IsError) ? 1 : 0;
        var result = executor.Execute(plan, progress, token);
        foreach (var item in result.Items)
        {
            logger.LogInformation("Result #{Id} {Status}: {Source} -> {Destination}; source removed={Removed}",
                item.Id, item.Status, item.Source, item.Destination, item.SourceRemoved);
            foreach (var d in item.Diagnostics.Where(d => d.Phase == ImportPhase.Execution)) LogDiagnostic(d);
            foreach (var sidecar in item.Sidecars)
                logger.LogInformation("Sidecar {Path}: deleted={Deleted}", sidecar.Path, sidecar.Deleted);
        }
        foreach (var pair in result.Statistics.OrderBy(p => p.Key))
            logger.LogInformation("Result {Status}: {Count}", pair.Key, pair.Value);
        if (result.Cancelled) return 130;
        if (result.Items.Any(i => i.Status == ImportStatus.RequiresReplanning)) return 2;
        return plan.Diagnostics.Any(d => d.IsError) ||
            result.Items.Any(i => i.Status is ImportStatus.Error or ImportStatus.PartialSuccess) ? 1 : 0;
    }

    private void LogDiagnostic(ImportDiagnostic d) =>
        logger.Log(d.IsError ? LogLevel.Error : LogLevel.Warning,
            "#{Id} {Phase}/{Code}: {Source} -> {Destination}: {Message}", d.ItemId, d.Phase, d.Code, d.Source, d.Destination, d.Message);

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
