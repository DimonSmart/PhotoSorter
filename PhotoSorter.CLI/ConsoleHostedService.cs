using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PhotoSorterEngine.Interfaces;
using PhotoSorterEngine;
using Microsoft.Extensions.Options;
using static PhotoSorterEngine.MediaTypeExtensions;
using static PhotoSorterEngine.Interfaces.IFileReoderer.FileReorderResultCode;
using PhotoSorter.CLI.Extensions;
using System.Text;

namespace PhotoSorter.CLI
{
    internal sealed class ConsoleHostedService : IHostedService
    {
        private readonly ILogger _logger;
        private readonly IHostApplicationLifetime _appLifetime;
        private readonly IOptions<PhotoSorterSettings> _photoSorterSettings;
        private readonly IFileEnumerator _fileEnumerator;
        private readonly IFileReorderCalculator _fileReorderCalculator;
        private readonly IFileReoderer _fileReorderer;
        private int? _exitCode;

        public ConsoleHostedService(
            ILogger<ConsoleHostedService> logger,
            IHostApplicationLifetime appLifetime,
            IOptions<PhotoSorterSettings> photoSorterSettings,
            IFileEnumerator fileEnumerator,
            IFileReorderCalculator fileReorderCalculator,
            IFileReoderer fileMover)
        {
            _logger = logger;
            _appLifetime = appLifetime;
            _photoSorterSettings = photoSorterSettings;
            _fileEnumerator = fileEnumerator;
            _fileReorderCalculator = fileReorderCalculator;
            _fileReorderer = fileMover;
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _logger.LogInformation("Starting with arguments:'{Arguments}'", string.Join(" ", Environment.GetCommandLineArgs()));

            _appLifetime.ApplicationStarted.Register(() =>
            {
                Task.Run(() =>
                {
                    try
                    {
                        DoSort();
                        _exitCode = 0;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Unhandled exception!");
                        _exitCode = 1;
                    }
                    finally
                    {
                        _appLifetime.StopApplication();
                    }
                });
            });

            return Task.CompletedTask;
        }

        private void DoSort()
        {
            _logger.LogInformation("PhotoSorter started!");

            var action = _photoSorterSettings.Value.Action;
            if (!Enum.IsDefined(action) || action == PhotoSorterActions.Help)
            {
                ShowHelp();
                return;
            }

            var parameters = GetPhotoSorterParameters(_photoSorterSettings);
            ShowPhotoSorterParameters(parameters);

            var sourceFiles = _fileEnumerator.EnumerateFiles(parameters.SourceDirectory, MediaType.All);
            _logger.LogInformation("Files to sort:'{FilesCount}'", sourceFiles.Files.Count);

            var fileReorderCalculationDescription = _fileReorderCalculator
                .Calculate(sourceFiles,
                           new ReorderParameters(
                               parameters.DestinationDirectory,
                               parameters.NamePattern,
                               parameters.UseFileCreationDateIfNoExif),
                               new Progress<IFileReorderCalculator.ProgressReport>(SortProgressIndicator));
            LogFileReorderCalculationErrors(fileReorderCalculationDescription);
            LogDateAnalyses(fileReorderCalculationDescription);

            if (parameters.Action == PhotoSorterActions.TestOnly)
            {
                return;
            }

            var fileReorderParameters = new FileReorderParameters
            {
                UseCopyInsteadOfMove = parameters.UseCopyInsteadOfMove,
                ComplimentaryFileExtensionsToDelete = parameters.ComplimentaryFileExtensionsToDelete
            };

            var moveResults = _fileReorderer.Reorder(
                fileReorderParameters,
                fileReorderCalculationDescription.FileReorderRequests,
                new Progress<IFileReoderer.ProgressReport>(MoveProgressIndicator));

            LogFileReorderErrors(moveResults);

            LogFileReorderResults(moveResults);
        }

        private void LogFileReorderResults(IReadOnlyCollection<FileReorderResult> moveResults)
        {
            var groupedResults = moveResults.GroupBy(_ => _.ResultCode).Select(_ => (Result: _.Key, Count: _.Count()));

            var sb = new StringBuilder();
            foreach (var (Result, Count) in groupedResults)
            {
                sb.AppendLine($"{Result.GetDescription()}: {Count}");
            }
            _logger.LogInformation("{ResultStatistics}", sb.ToString());
        }

        private void LogFileReorderErrors(IReadOnlyCollection<FileReorderResult> moveResults)
        {
            var moveWithErrors = moveResults.Where(_ => _.ResultCode == MoveError);

            if (moveWithErrors.Any())
            {
                _logger.LogInformation("Files reorder completed with:'{ErrorsCount}' errors", moveResults.Count);
                _logger.LogInformation("Errors samples (top 10):'{Errors}'", moveWithErrors.Select(e => $"{e}{Environment.NewLine}").Take(10));
            }
            else
            {
                _logger.LogInformation("Files reorder completed without errors");
            }
        }

        private const string HelpText =
$@" PhotoSorter.CLI.exe
{nameof(PhotoSorterActions.Help)}
Show this help without requiring source or destination folders.

{nameof(PhotoSorterActions.TestOnly)}
This action perform all preparations and calculations, except
the real files (copying/moving).

{nameof(PhotoSorterActions.Sort)}
This action perform files sorting.
We recommend setting UseCopyInsteadOfMove to perform copy-style photo sorting.

The are two main usage styles:
First: Source directory pointed to removable drive, Destination - pointed to you photo storage
In this case application import and sort photos by dates.

Second: Source and destination directories point the same folder.
In this case we perform onplace sorting.
It's better to use move style operation option to avoid files duplication

Main parameters:
    Use the PhotoSorter: prefix for command-line configuration keys.
    ""Action"" - [{nameof(PhotoSorterActions.Help)}, {nameof(PhotoSorterActions.TestOnly)}, {nameof(PhotoSorterActions.Sort)}]
    ""SourceDirectory"" - Full path to source folder. Example: ""D:\\DCIM\\"",
    ""DestinationDirectory"" - Full path to destination folder. Example: ""C:\\Photos\\"",
    ""NamePattern"" - Destination subfolders naming strategy. Example: ""%YYYY%\\%Comment%%YYYY%-%MM%-%DD%%Comment%"",
    ""UseFileCreationDateIfNoExif"" - Use filesystem creation date when capture/recording metadata are unavailable
    ""DateDiagnostics"" - true to print every candidate, reason and diagnostic
";
        private void ShowHelp()
        {
            _logger.LogInformation(HelpText);
        }

        private const int ProgressDevider = 50;

        void SortProgressIndicator(IFileReorderCalculator.ProgressReport r)
        {
            if (r.Current != 1 && r.Current != r.Total && r.Current % ProgressDevider != 0)
            {
                return;
            }

            _logger.LogInformation("{Current} of {Total}", r.Current, r.Total);
        }

        void MoveProgressIndicator(IFileReoderer.ProgressReport r)
        {
            if (r.Current != 1 && r.Current != r.Total && r.Current % ProgressDevider != 0)
            {
                return;
            }

            _logger.LogInformation("Move {Current} of {Total}", r.Current, r.Total);
        }

        private void LogDateAnalyses(FileReorderCalculationDescription result)
        {
            var verbose = _photoSorterSettings.Value.DateDiagnostics;
            foreach (var request in result.FileReorderRequests)
            {
                if (request.DateAnalysis is not { } analysis) continue;
                if (verbose || _photoSorterSettings.Value.Action == PhotoSorterActions.TestOnly)
                    _logger.LogInformation("Plan: {Source} -> {Destination}; {Date}; {SourceKind}/{Tag}; {Certainty}; {Reason}; {Status}",
                        request.SourceFileName, request.DestinationFileName, analysis.OrganizationDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        analysis.Selected?.Source, analysis.Selected?.TagName, analysis.Selected?.TimeZoneCertainty, analysis.Selected?.ReasonCode,
                        request.AlreadyInPlace ? "Already in place" : "Organize");
                if (verbose || _photoSorterSettings.Value.Action == PhotoSorterActions.TestOnly)
                    foreach (var warning in analysis.Diagnostics)
                        _logger.LogWarning("{File}: {Code}: {Message}", request.SourceFileName, warning.Code, warning.Message);
                if (verbose) LogCandidates(request.SourceFileName, analysis);
            }
            foreach (var error in result.Errors)
            {
                if (verbose || _photoSorterSettings.Value.Action == PhotoSorterActions.TestOnly)
                    _logger.LogWarning("Skipped {File}: {Error}", error.OriginalFileName, error.Error);
                if (verbose && error.DateAnalysis is { } analysis) LogCandidates(error.OriginalFileName, analysis);
            }
            var analyses = result.FileReorderRequests.Select(r => r.DateAnalysis).Concat(result.Errors.Select(r => r.DateAnalysis))
                .OfType<MediaDateAnalysis>().ToArray();
            foreach (var group in analyses.SelectMany(a => a.Diagnostics).GroupBy(d => d.Code))
                _logger.LogInformation("Date diagnostic {Code}: {Count}", group.Key, group.Count());
            foreach (var group in analyses.Where(a => a.Selected is not null).GroupBy(a => a.Selected!.Source))
                _logger.LogInformation("Selected date source {Source}: {Count}", group.Key, group.Count());
        }

        private void LogCandidates(string file, MediaDateAnalysis analysis)
        {
            _logger.LogInformation("{File}: IPTC checksum: {Checksum}", file, analysis.IptcChecksum);
            foreach (var c in analysis.Candidates)
                _logger.LogInformation("{File}: #{Id} {Source}/{Tag} raw={Raw}; date={Date} time={Time} offset={Offset}; {Certainty}; {Kind}; {Status}; {Reason}",
                    file, c.Id, c.Source, c.TagName, c.RawValue, c.Date, c.Time, c.UtcOffset, c.TimeZoneCertainty,
                    c.SemanticKind, c.SelectionStatus, c.ReasonCode);
        }

        private void LogFileReorderCalculationErrors(FileReorderCalculationDescription result)
        {
            if (result.Errors.Count > 0)
            {
                _logger.LogInformation("Files sort completed with:'{ErrorsCount}' errors", result.Errors.Count);
                _logger.LogInformation("Errors samples:'{Errors}'", result.Errors.Select(e => $"{e}{Environment.NewLine}").Take(10));
            }
            else
            {
                _logger.LogInformation("Files sort completed without errors");
            }
        }

        internal static PhotoSorterParameters GetPhotoSorterParameters(IOptions<PhotoSorterSettings> photoSorterSettings)
        {
            var sourceDirectory = photoSorterSettings.Value.SourceDirectory;
            if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
            {
                throw new Exception($"Source folder:'{sourceDirectory}' must be specified and exists!");
            }

            var destinationDirectory = photoSorterSettings.Value.DestinationDirectory;
            if (string.IsNullOrWhiteSpace(destinationDirectory) || !Directory.Exists(destinationDirectory))
            {
                throw new Exception($"Destination folder:'{destinationDirectory}' must be specified and exists!");
            }

            var namePattern = photoSorterSettings.Value.NamePattern;
            if (string.IsNullOrEmpty(namePattern))
            {
                throw new Exception("Name pattern must be specified!");
            }

            var useFileCreationDateIfNoExif = photoSorterSettings.Value.UseFileCreationDateIfNoExif;

            var action = photoSorterSettings.Value.Action;
            if (!Enum.IsDefined(action))
            {
                action = PhotoSorterActions.Help;
            }

            var useCopyInsteadOfMove = photoSorterSettings.Value.UseCopyInsteadOfMove;

            var complimentaryFileExtensionsToDelete = photoSorterSettings.Value.ComplimentaryFileExtensionsToDelete ?? Array.Empty<string>();

            return new PhotoSorterParameters(
                action,
                sourceDirectory,
                destinationDirectory,
                namePattern,
                useFileCreationDateIfNoExif,
                useCopyInsteadOfMove,
                complimentaryFileExtensionsToDelete);
        }

        public void ShowPhotoSorterParameters(PhotoSorterParameters parameters)
        {
            var launchParameters = $@"
{nameof(PhotoSorterParameters.Action)}:'{parameters.Action}'
{nameof(PhotoSorterParameters.SourceDirectory)}:'{parameters.SourceDirectory}'
{nameof(PhotoSorterParameters.DestinationDirectory)}:'{parameters.DestinationDirectory}'
{nameof(PhotoSorterParameters.NamePattern)}:'{parameters.NamePattern}'
{nameof(PhotoSorterParameters.UseFileCreationDateIfNoExif)}:'{parameters.UseFileCreationDateIfNoExif}'
{nameof(PhotoSorterParameters.UseCopyInsteadOfMove)}:'{parameters.UseCopyInsteadOfMove}'
{nameof(PhotoSorterParameters.ComplimentaryFileExtensionsToDelete)}:'{string.Join(", ", parameters.ComplimentaryFileExtensionsToDelete)}'";

            _logger.LogInformation("Launch parameters: {PhotoSorterParameters}", launchParameters);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _logger.LogDebug("Exiting with return code: {ExitCode}", _exitCode);

            // Exit code may be null if the user cancelled via Ctrl+C/SIGTERM
            Environment.ExitCode = _exitCode.GetValueOrDefault(-1);
            return Task.CompletedTask;
        }
    }
}