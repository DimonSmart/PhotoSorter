using FFMediaToolkit.Decoding;
using MetadataExtractor;
using MetadataExtractor.Formats.Avi;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Iptc;
using MetadataExtractor.Formats.Photoshop;
using MetadataExtractor.Formats.Xmp;
using PhotoSorterEngine.Interfaces;
using System.Globalization;
using System.IO.Abstractions;

namespace PhotoSorterEngine;

public class FileCreationDatetimeExtractor : IFileCreationDatetimeExtractor
{
    private readonly IFileSystem _fileSystem;
    private readonly Func<string, string?> _readFfmpeg;

    public FileCreationDatetimeExtractor(IFileSystem fileSystem) : this(fileSystem, ReadFfmpeg) { }

    public FileCreationDatetimeExtractor(IFileSystem fileSystem, Func<string, string?> readFfmpeg)
    {
        _fileSystem = fileSystem;
        _readFfmpeg = readFfmpeg;
    }

    public MediaDateAnalysis Extract(string fileName, bool useFileCreationDateIfNoExif)
    {
        var candidates = new List<MediaDateCandidate>();
        var diagnostics = new List<MediaDateDiagnostic>();
        var checksum = IptcChecksumState.Absent;
        IReadOnlyList<MediaProperty> properties = [];
        var extension = Path.GetExtension(fileName);
        // INSP is a still-image container; INSV is a video container.
        bool video = MediaTypeExtensions.IsVideo(extension) &&
            !extension.Equals(MediaTypeExtensions.Insp, StringComparison.OrdinalIgnoreCase);
        try
        {
            using var stream = _fileSystem.File.OpenRead(fileName);
            bool quickTime = video && QuickTimeDateReader.IsQuickTime(stream);
            if (quickTime)
            {
                try { QuickTimeDateReader.Read(stream, candidates, diagnostics); }
                catch (Exception ex) { diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, $"QuickTime: {ex.Message}")); }
            }
            stream.Position = 0;
            IReadOnlyList<MetadataExtractor.Directory> directories = [];
            try { directories = ImageMetadataReader.ReadMetadata(stream, fileName); }
            catch (Exception ex) { diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, ex.Message)); }
            CollectDirectories(directories, candidates, diagnostics);
            try { properties = CollectProperties(directories); }
            catch (Exception) { /* Optional display metadata must not change date selection. */ }
            if (directories.OfType<IptcDirectory>().Any())
            {
                var digest = directories.OfType<PhotoshopDirectory>()
                    .Select(d => d.GetObject(PhotoshopDirectory.TagCaptionDigest)).OfType<byte[]>().FirstOrDefault();
                try { checksum = IptcDigestReader.Read(stream, digest); }
                catch (Exception ex)
                {
                    checksum = IptcChecksumState.Unavailable;
                    diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, $"IPTC digest: {ex.Message}"));
                }
            }
            if (video)
            {
                try
                {
                    var raw = _readFfmpeg(fileName);
                    if (raw is not null)
                    {
                        var parsed = MediaDateParser.Parse(MediaDateSource.FFmpeg, "creation_time", raw, MediaDateKind.Recording);
                        // FFmpeg can synthesize an ISO UTC string from a movie-header integer.
                        // Do not mistake a matching synthesized UTC string for an explicit source offset.
                        if (parsed.UtcOffset == TimeSpan.Zero && candidates.Any(c =>
                            c.TimeZoneCertainty == TimeZoneCertainty.FormatConventionUtc &&
                            c.SemanticKind == MediaDateKind.Recording && c.Date == parsed.Date && c.Time == parsed.Time))
                            parsed = parsed with { TimeZoneCertainty = TimeZoneCertainty.FormatConventionUtc };
                        candidates.Add(parsed);
                    }
                }
                catch (Exception ex) { diagnostics.Add(new(MediaDateDiagnosticCode.FFmpegUnavailable, ex.Message)); }
            }
            if (candidates.Count == 0)
                diagnostics.Add(new(MediaDateDiagnosticCode.NoMetadata, "No supported media date tags were found."));
            AddFileDate("CreationTime", MediaDateKind.FileCreation, () => _fileSystem.File.GetCreationTimeUtc(fileName));
            AddFileDate("LastWriteTime", MediaDateKind.FileModification, () => _fileSystem.File.GetLastWriteTimeUtc(fileName));
        }
        catch (Exception ex)
        {
            diagnostics.Add(new(MediaDateDiagnosticCode.FileReadFailed, ex.Message));
        }
        return MediaDateSelector.Select(candidates, video, useFileCreationDateIfNoExif, checksum, diagnostics) with { Properties = properties };

        void AddFileDate(string tag, MediaDateKind kind, Func<DateTime> read)
        {
            try
            {
                var date = read();
                candidates.Add(MediaDateParser.FromUtc(MediaDateSource.FileSystem, tag,
                    date.ToString("O", CultureInfo.InvariantCulture), date, kind, TimeZoneCertainty.FileSystemUtc));
            }
            catch (Exception ex) { diagnostics.Add(new(MediaDateDiagnosticCode.FileReadFailed, $"{tag}: {ex.Message}")); }
        }
    }

    private static IReadOnlyList<MediaProperty> CollectProperties(IReadOnlyList<MetadataExtractor.Directory> directories)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Image Width", "Image Height", "Exif Image Width", "Exif Image Height",
            "Make", "Model", "Lens Model", "Lens Make", "Lens Specification", "Lens",
            "Exposure Time", "F-Number", "ISO Speed Ratings", "ISO Speed", "Photographic Sensitivity",
            "Focal Length", "Focal Length 35", "Exposure Program", "Flash", "Orientation", "White Balance"
        };
        var result = new List<MediaProperty>();
        foreach (var directory in directories)
        {
            foreach (var tag in directory.Tags)
            {
                try
                {
                    if (names.Contains(tag.Name) && tag.Description is { Length: > 0 } value)
                        result.Add(new(tag.Name, value));
                }
                catch (Exception) { /* Optional display metadata must not change date selection. */ }
            }
        }
        return result.Distinct().ToArray();
    }

    private static string? ReadFfmpeg(string fileName)
    {
        FFmpegRuntime.EnsureConfigured();
        using var file = MediaFile.Open(fileName);
        return file.Info.Metadata.Metadata.TryGetValue("creation_time", out var raw) ? raw : null;
    }

    public static void CollectDirectories(IReadOnlyList<MetadataExtractor.Directory> directories,
        ICollection<MediaDateCandidate> candidates, ICollection<MediaDateDiagnostic> diagnostics)
    {
        foreach (var directory in directories)
        {
            foreach (var error in directory.Errors)
                diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, $"{directory.Name}: {error}"));
            try
            {
                switch (directory)
                {
                    case ExifSubIfdDirectory sub:
                        Exif(sub, 0x9003, "DateTimeOriginal", MediaDateKind.OriginalCapture, 0x9011, 0x9291);
                        Exif(sub, 0x9004, "DateTimeDigitized", MediaDateKind.Digitization, 0x9012, 0x9292);
                        break;
                    case ExifIfd0Directory ifd:
                        var related = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault(d => ReferenceEquals(d.Parent, ifd));
                        Exif(ifd, 0x0132, "DateTime", MediaDateKind.Modification, 0x9010, 0x9290, related);
                        Exif(ifd, 0x9003, "DateTimeOriginal", MediaDateKind.OriginalCapture, 0x9011, 0x9291, related);
                        Exif(ifd, 0x9004, "DateTimeDigitized", MediaDateKind.Digitization, 0x9012, 0x9292, related);
                        break;
                    case XmpDirectory xmp:
                    {
                        var properties = xmp.GetXmpProperties();
                        Xmp("photoshop:DateCreated", MediaDateKind.OriginalCapture);
                        Xmp("xmp:CreateDate", MediaDateKind.Digitization);
                        Xmp("xmp:ModifyDate", MediaDateKind.Modification);
                        break;
                        void Xmp(string tag, MediaDateKind kind)
                        {
                            if (properties.TryGetValue(tag, out var raw))
                                candidates.Add(MediaDateParser.Parse(MediaDateSource.Xmp, tag, raw, kind));
                        }
                    }
                    case IptcDirectory iptc:
                        Iptc(iptc, IptcDirectory.TagDateCreated, IptcDirectory.TagTimeCreated, "DateCreated + TimeCreated", MediaDateKind.OriginalCapture);
                        Iptc(iptc, IptcDirectory.TagDigitalDateCreated, IptcDirectory.TagDigitalTimeCreated, "DigitalCreationDate + DigitalCreationTime", MediaDateKind.Digitization);
                        break;
                    case AviDirectory avi when avi.GetString(AviDirectory.TagDateTimeOriginal) is string raw:
                        var parsed = MediaDateParser.Parse(MediaDateSource.Avi, "DateTimeOriginal", raw, MediaDateKind.Recording);
                        if (!parsed.Date.HasValue && DateTime.TryParseExact(raw.Trim().TrimEnd('\0'),
                            ["ddd MMM d HH:mm:ss yyyy", "ddd MMM dd HH:mm:ss yyyy"],
                            CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dt))
                            parsed = MediaDateParser.Parse(MediaDateSource.Avi, "DateTimeOriginal",
                                dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture), MediaDateKind.Recording) with { RawValue = raw };
                        candidates.Add(parsed);
                        break;
                }
            }
            catch (Exception ex) { diagnostics.Add(new(MediaDateDiagnosticCode.MetadataReadFailed, $"{directory.Name}: {ex.Message}")); }
        }

        void Exif(MetadataExtractor.Directory directory, int date, string tag, MediaDateKind kind, int offset, int fraction,
            MetadataExtractor.Directory? related = null)
        {
            if (directory.GetString(date) is string raw)
                candidates.Add(MediaDateParser.Parse(MediaDateSource.Exif, tag, raw, kind,
                    directory.GetString(offset) ?? related?.GetString(offset), directory.GetString(fraction) ?? related?.GetString(fraction)));
        }

        void Iptc(IptcDirectory directory, int date, int time, string tag, MediaDateKind kind)
        {
            var rawDate = directory.GetString(date);
            var rawTime = directory.GetString(time);
            if (rawDate is not null || rawTime is not null)
            {
                // In TIFF/DNG, an IIM block in IFD0 takes precedence over a duplicate
                // inside its Photoshop resources. The digest reader uses that same block.
                bool secondary = directory.Parent is PhotoshopDirectory photoshop &&
                    photoshop.Parent is ExifIfd0Directory ifd &&
                    directories.OfType<IptcDirectory>().Any(d => ReferenceEquals(d.Parent, ifd));
                candidates.Add(MediaDateParser.Parse(MediaDateSource.Iptc, tag,
                    (rawDate ?? "") + (string.IsNullOrWhiteSpace(rawTime) ? "" : "T" + rawTime), kind)
                    with { IsSecondaryRepresentation = secondary });
            }
        }
    }
}
