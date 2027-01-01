using System.IO.Abstractions;
using System.Text.RegularExpressions;
using PhotoSorterEngine.Interfaces;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorterEngine;

// Build the filename index once per candidate date folder. Prefix boundaries
// preserve the original camera stem, including any underscores it already has.
internal sealed class ExistingMediaIndex(IFileSystem fs, ImportFileOperations io, IRenamer renamer, ImportOptions options)
{
    private readonly Dictionary<string, ILookup<string, string>> names = new(StringComparer.Ordinal);
    private readonly Dictionary<DateOnly, string[]> directories = new();

    internal IEnumerable<string> Candidates(ImportItem item, CancellationToken token)
    {
        var day = item.DateAnalysis!.OrganizationDate!.Value;
        if (!directories.TryGetValue(day, out var folders))
        {
            folders = new[] { 0, -1, 1 }.Where(offset => day.DayNumber + offset >= DateOnly.MinValue.DayNumber &&
                    day.DayNumber + offset <= DateOnly.MaxValue.DayNumber)
                .SelectMany(offset => MatchingDirectories(item.Source, day.AddDays(offset), token))
                .Distinct(StringComparer.Ordinal).ToArray();
            directories.Add(day, folders);
        }

        string stem = Path.GetFileNameWithoutExtension(item.Source);
        string extension = Path.GetExtension(item.Source);
        foreach (var dir in folders.Prepend(Path.GetDirectoryName(item.InitialDestination!)!).Distinct(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (!names.TryGetValue(dir, out var index))
            {
                var paths = fs.Directory.Exists(dir) ? fs.Directory.EnumerateFiles(dir).Order(StringComparer.Ordinal).ToArray() : [];
                index = paths.Where(path => All.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    .SelectMany(path => Keys(Path.GetFileNameWithoutExtension(path)).Select(key => (key, path)))
                    .ToLookup(pair => pair.key, pair => pair.path, StringComparer.OrdinalIgnoreCase);
                names.Add(dir, index);
            }
            foreach (var path in index[stem])
            {
                token.ThrowIfCancellationRequested();
                if (Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) ||
                    item.MediaType == MediaType.Images && Images.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    yield return path;
            }
        }
    }

    private IEnumerable<string> MatchingDirectories(string source, DateOnly day, CancellationToken token)
    {
        var expected = Path.GetDirectoryName(Path.GetFullPath(renamer.Rename(source, day.ToDateTime(TimeOnly.MinValue),
            options.DestinationDirectory, options.NamePattern, System.Globalization.CultureInfo.GetCultureInfo(options.CultureName))))!;
        string relative = Path.GetRelativePath(options.DestinationDirectory, expected);
        var parents = new[] { options.DestinationDirectory }.AsEnumerable();
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            parents = parents.SelectMany(parent => Matches(parent, part, token)).ToArray();
        }
        return parents;
    }

    private IEnumerable<string> Matches(string parent, string part, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!part.Contains("%Comment%", StringComparison.OrdinalIgnoreCase))
        {
            var path = Path.Combine(parent, part);
            if (SafeDirectory(path)) yield return path;
            yield break;
        }
        if (!SafeDirectory(parent)) yield break;
        var expression = "\\A" + string.Join(".*", Regex.Split(part, "%Comment%", RegexOptions.IgnoreCase).Select(Regex.Escape)) + "\\z";
        foreach (var path in fs.Directory.EnumerateDirectories(parent).Order(StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if (SafeDirectory(path) && Regex.IsMatch(Path.GetFileName(path), expression,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking))
                yield return path;
        }
    }

    private bool SafeDirectory(string path) => fs.Directory.Exists(path) &&
        io.Attributes(path) is FileAttributes attrs && !attrs.HasFlag(FileAttributes.ReparsePoint);

    private static IEnumerable<string> Keys(string stem)
    {
        yield return stem;
        for (int i = 1; i < stem.Length; i++)
            if (stem[i] == '_') yield return stem[..i];
    }
}
