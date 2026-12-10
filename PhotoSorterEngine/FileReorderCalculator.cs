using System.IO.Enumeration;
using System.Text.RegularExpressions;
using PhotoSorterEngine.Interfaces;

namespace PhotoSorterEngine
{
    public class FileReorderCalculator : IFileReorderCalculator
    {
        private readonly IRenamer _renamer;
        private readonly IFileCreationDatetimeExtractor _fileCreationDatetimeExtractor;

        public FileReorderCalculator(IRenamer renamer, IFileCreationDatetimeExtractor fileCreationDatetimeExtractor)
        {
            _renamer = renamer;
            _fileCreationDatetimeExtractor = fileCreationDatetimeExtractor;
        }

        public FileReorderCalculationDescription Calculate(SourceFiles sourceFiles, ReorderParameters sortParameters, IProgress<IFileReorderCalculator.ProgressReport>? progressReport = null)
        {
            var fileMoveCalculationResults = new List<FileReorderRequest>();
            var fileMoveRequestsWithErrors = new List<FileReorderError>();
            var currentFileNumber = 1;
            foreach (var file in sourceFiles.Files)
            {
                progressReport?.Report(
                    new IFileReorderCalculator.ProgressReport(
                        Total: sourceFiles.Files.Count,
                        Current: currentFileNumber++,
                        Ok: fileMoveCalculationResults.Count,
                        Errors: fileMoveRequestsWithErrors.Count,
                        CurrentFile: file));
                var analysis = _fileCreationDatetimeExtractor.Extract(file, sortParameters.UseFileCreationDateIfNoExif);
                if (analysis.OrganizationDate is DateOnly date)
                {

                    var dateTime = date.ToDateTime(TimeOnly.MinValue); // Renamer uses calendar components only.
                    if (IsAlreadyInPlace(file, dateTime, sortParameters.DestinationFolder, sortParameters.NamePattern, true, out var actualLocation))
                    {
                        fileMoveCalculationResults.Add(new FileReorderRequest(file, actualLocation, true, "On the spot") { DateAnalysis = analysis });
                        continue;
                    }

                    var newFileName = _renamer.Rename(file, dateTime, sortParameters.DestinationFolder, sortParameters.NamePattern);
                    newFileName = RemoveCommentTag(newFileName);

                    // Move needed
                    fileMoveCalculationResults.Add(new FileReorderRequest(file, newFileName, false, string.Empty) { DateAnalysis = analysis });
                }
                else
                {
                    fileMoveRequestsWithErrors.Add(new FileReorderError(file, string.Join("; ", analysis.Diagnostics.Select(d => d.Message))) { DateAnalysis = analysis });
                }
            }

            fileMoveCalculationResults = RenameDuplicatesIfExists(fileMoveCalculationResults).ToList();
            return new FileReorderCalculationDescription(fileMoveCalculationResults, fileMoveRequestsWithErrors);
        }


        public static IEnumerable<FileReorderRequest> RenameDuplicatesIfExists(IEnumerable<FileReorderRequest> requests)
        {
            var directories = new Dictionary<string, List<string>>();
            foreach (var request in requests)
            {
                var directory = Path.GetDirectoryName(request.DestinationFileName)!;
                var fileNameOnly = Path.GetFileName(request.DestinationFileName);

                if (directories.TryGetValue(directory, out var fileList))
                {
                    var newFileName = GetNonExistFileName(fileNameOnly, fileList.ToHashSet());
                    fileList.Add(newFileName);
                    yield return request with { DestinationFileName = Path.Combine(directory, newFileName) };
                    continue;
                }

                directories.Add(directory, new List<string> { fileNameOnly });
                yield return request;
            }
        }

        internal static string GetNonExistFileName(string fileNameOnly, HashSet<string> fileList)
        {
            if (!fileList.Contains(fileNameOnly))
            {
                return fileNameOnly;
            }

            var fileNameWithoutExtension = Path.GetFileNameWithoutExtension(fileNameOnly);
            var extension = Path.GetExtension(fileNameOnly);
            int counter = 0;
            while (true)
            {
                counter++;
                var fileNameToTest = Path.ChangeExtension($"{fileNameWithoutExtension}_{counter}", extension);
                if (!fileList.Contains(fileNameToTest))
                {
                    return fileNameToTest;
                }
            }
        }

        private static string RemoveCommentTag(string path)
        {
            return path.Replace("%Comment%", string.Empty);
        }

        private bool IsAlreadyInPlace(string file, DateTime dateTime, string destinationFolder, string namePattern, bool oneDayTolerant, out string actualLocation)
        {
            if (IsAlreadyInPlace(file, dateTime, destinationFolder, namePattern, out actualLocation))
            {
                return true;
            }

            if (!oneDayTolerant)
            {
                return false;
            }

            // Valid metadata can contain the first or last representable calendar day.
            if (dateTime.Date < DateTime.MaxValue.Date &&
                IsAlreadyInPlace(file, dateTime.AddDays(1), destinationFolder, namePattern, out actualLocation))
                return true;

            return dateTime.Date > DateTime.MinValue.Date &&
                IsAlreadyInPlace(file, dateTime.AddDays(-1), destinationFolder, namePattern, out actualLocation);
        }

        private bool IsAlreadyInPlace(string fileName, DateTime dateTime, string destinationFolder, string namePattern, out string actualLocation)
        {
            actualLocation = fileName;
            var newFileName = _renamer.Rename(fileName, dateTime, destinationFolder, namePattern);
            var parts = newFileName.Split("%Comment%").Select(s => Regex.Escape(s));
            var pattern = string.Join(".*", parts);
            var match = Regex.Match(fileName, pattern);
            if (match.Success)
            {
                actualLocation = match.Value;
            }
            return match.Success;
        }
    }
}