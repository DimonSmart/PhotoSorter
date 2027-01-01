using System.IO.Abstractions;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using PhotoSorterEngine.Interfaces;
using static PhotoSorterEngine.MediaTypeExtensions;

namespace PhotoSorterEngine;

public enum MediaMatchKind { IdenticalFile, SamePixels, RotatedPixels, Reencoded, PossibleMatch }
public sealed record MediaMatch(string Path, MediaMatchKind Kind, int RotationDegrees = 0,
    bool CaptureTimeMatches = false, double? MeanDifference = null)
{
    public bool Confirmed => Kind != MediaMatchKind.PossibleMatch;
}

// Compare only plausible filename/date-folder candidates, not an entire library.
// Byte equality is the sole proof that authorizes deleting a duplicate source.
internal sealed class MediaComparisonService(IFileSystem fs, ImportFileOperations io, IFileCreationDatetimeExtractor dates)
{
    private sealed record Image(int Width, int Height, byte[] Rgba, int Orientation);
    private const int PixelLimit = 32_000_000;
    private const int GridSize = 128;

    internal MediaMatch? Compare(string source, string candidate, MediaDateAnalysis? sourceDate, CancellationToken token)
    {
        if (io.Identical(source, candidate, token)) return new(candidate, MediaMatchKind.IdenticalFile);
        if (!IsSupported(source) || !IsSupported(candidate)) return null;
        try
        {
            var a = Decode(source, token);
            var b = Decode(candidate, token);
            if (a is null || b is null) return null;
            int[] angles = [0, 90, 180, 270];
            foreach (int angle in angles)
                if (Fits(a, b, angle) && SamePixels(a, b, angle, token))
                    return new(candidate, angle != 0 || a.Orientation != b.Orientation
                        ? MediaMatchKind.RotatedPixels : MediaMatchKind.SamePixels,
                        angle == 0 ? OrientationDelta(a.Orientation, b.Orientation) : angle);

            if (!angles.Any(angle => Fits(a, b, angle))) return null;
            // Small grid of area-averaged RGBA cells. Do not ignore a localized edit
            // merely because the average over the entire photograph is small.
            var ga = Sample(a, token);
            var gb = Sample(b, token);
            var best = angles.Where(angle => Fits(a, b, angle))
                .Select(angle => (Angle: angle, Difference: Difference(ga, gb, angle)))
                .OrderBy(v => v.Difference.Mean).First();
            if (best.Difference.Mean > 8 || best.Difference.MaxCell > 24) return null;
            var captureMatches = SameCapture(sourceDate ?? dates.Extract(source, false), dates.Extract(candidate, false));
            // Do not treat lossy resemblance of a lossless image as proof.
            var strong = captureMatches && IsJpeg(source) && IsJpeg(candidate) &&
                best.Difference.Mean <= 2 && best.Difference.MaxCell <= 12;
            return new(candidate, strong ? MediaMatchKind.Reencoded : MediaMatchKind.PossibleMatch,
                best.Angle == 0 ? OrientationDelta(a.Orientation, b.Orientation) : best.Angle, captureMatches, best.Difference.Mean);
        }
        catch (Exception ex) when (ImportFileOperations.Recoverable(ex) ||
            ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            // Unsupported or unreadable image is not evidence of duplication.
            return null;
        }
    }

    private static bool IsJpeg(string path) =>
        new[] { Jpg, Jpeg }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private bool IsSupported(string path)
    {
        var ext = Path.GetExtension(path);
        if (!new[] { Jpg, Jpeg, Png }.Contains(ext, StringComparer.OrdinalIgnoreCase)) return false;
        using var stream = fs.File.OpenRead(path);
        Span<byte> header = stackalloc byte[8];
        int n = stream.ReadAtLeast(header, header.Length, throwIfEndOfStream: false);
        return (n >= 3 && header[0] == 255 && header[1] == 216 && header[2] == 255) ||
            (n == 8 && header.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
    }

    private Image? Decode(string path, CancellationToken token)
    {
        var (w, h) = FFmpegRuntime.ReadSize(path, token);
        if (w <= 0 || h <= 0 || (long)w * h > PixelLimit) return null;
        int count = checked(w * h * 4);
        var bytes = FFmpegRuntime.Run("ffmpeg", ["-v", "error", "-nostdin", "-max_alloc", "134217728",
            "-filter_threads", "1", "-threads", "1", "-protocol_whitelist", "file,pipe", "-noautorotate",
            "-i", Path.GetFullPath(path), "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn",
            "-c:v", "rawvideo", "-pix_fmt", "rgba", "-threads", "1", "-f", "rawvideo", "pipe:1"], count, token);
        if (bytes.Length != count) return null;
        int orientation = 1;
        try
        {
            using var stream = fs.File.OpenRead(path);
            var exif = ImageMetadataReader.ReadMetadata(stream, path).OfType<ExifIfd0Directory>().FirstOrDefault();
            if (int.TryParse(exif?.GetString(0x0112), out var value)) orientation = value;
        }
        catch (Exception) when (!token.IsCancellationRequested) { /* Optional metadata; stored pixels still compare. */ }
        return new(w, h, bytes, orientation);
    }

    private static int OrientationDelta(int from, int to)
    {
        static int Degrees(int orientation) => orientation switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        return (Degrees(to) - Degrees(from) + 360) % 360;
    }

    private static bool Fits(Image a, Image b, int angle) => angle % 180 == 0
        ? a.Width == b.Width && a.Height == b.Height
        : a.Width == b.Height && a.Height == b.Width;

    private static (int X, int Y) Rotate(int x, int y, int width, int height, int angle) => angle switch
    {
        90 => (height - 1 - y, x), 180 => (width - 1 - x, height - 1 - y),
        270 => (y, width - 1 - x), _ => (x, y)
    };

    private static bool SamePixels(Image a, Image b, int angle, CancellationToken token)
    {
        for (int y = 0; y < a.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < a.Width; x++)
            {
                var (u, v) = Rotate(x, y, a.Width, a.Height, angle);
                int i = (y * a.Width + x) * 4, j = (v * b.Width + u) * 4;
                if (a.Rgba[i] != b.Rgba[j] || a.Rgba[i + 1] != b.Rgba[j + 1] || a.Rgba[i + 2] != b.Rgba[j + 2] || a.Rgba[i + 3] != b.Rgba[j + 3])
                    return false;
            }
        }
        return true;
    }

    private static byte[] Sample(Image image, CancellationToken token)
    {
        var grid = new byte[GridSize * GridSize * 4];
        for (int y = 0; y < GridSize; y++)
        {
            token.ThrowIfCancellationRequested();
            int y0 = y * image.Height / GridSize, y1 = Math.Max(y0 + 1, (y + 1) * image.Height / GridSize);
            for (int x = 0; x < GridSize; x++)
            {
                int x0 = x * image.Width / GridSize, x1 = Math.Max(x0 + 1, (x + 1) * image.Width / GridSize);
                int r = 0, g = 0, b = 0, alpha = 0;
                for (int v = y0; v < y1; v++)
                    for (int u = x0; u < x1; u++)
                    {
                        int p = (v * image.Width + u) * 4;
                        r += image.Rgba[p]; g += image.Rgba[p + 1]; b += image.Rgba[p + 2]; alpha += image.Rgba[p + 3];
                    }
                int n = (y1 - y0) * (x1 - x0), q = (y * GridSize + x) * 4;
                grid[q] = (byte)(r / n); grid[q + 1] = (byte)(g / n); grid[q + 2] = (byte)(b / n); grid[q + 3] = (byte)(alpha / n);
            }
        }
        return grid;
    }

    private static (double Mean, double MaxCell) Difference(byte[] a, byte[] b, int angle)
    {
        int total = 0, max = 0;
        for (int y = 0; y < GridSize; y++)
            for (int x = 0; x < GridSize; x++)
            {
                var (u, v) = Rotate(x, y, GridSize, GridSize, angle);
                int i = (y * GridSize + x) * 4, j = (v * GridSize + u) * 4;
                if (a[i + 3] != b[j + 3]) return (double.PositiveInfinity, double.PositiveInfinity);
                int delta = Math.Abs(a[i] - b[j]) + Math.Abs(a[i + 1] - b[j + 1]) + Math.Abs(a[i + 2] - b[j + 2]);
                total += delta; max = Math.Max(max, delta);
            }
        return ((double)total / (GridSize * GridSize * 3), max / 3d);
    }

    private static bool SameCapture(MediaDateAnalysis a, MediaDateAnalysis b)
    {
        static IEnumerable<MediaDateCandidate> Captures(MediaDateAnalysis analysis) => analysis.Candidates
            .Where(c => c.SemanticKind == MediaDateKind.OriginalCapture && c.Source != MediaDateSource.FileSystem &&
                c.Date.HasValue && c.Time.HasValue);
        return Captures(a).Any(x => Captures(b).Any(y => x.Date == y.Date && x.Time == y.Time &&
            (x.UtcOffset is null || y.UtcOffset is null || x.UtcOffset == y.UtcOffset)));
    }
}
