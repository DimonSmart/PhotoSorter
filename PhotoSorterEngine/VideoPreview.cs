namespace PhotoSorterEngine;

public sealed record VideoPreviewFrame(int Width, int Height, byte[] Rgba);

public static class VideoPreview
{
    public static VideoPreviewFrame ReadFirstFrame(string path, int maxDimension = 4096)
    {
        var (sourceWidth, sourceHeight) = FFmpegRuntime.ReadSize(path);
        if (sourceWidth <= 0 || sourceHeight <= 0 || (long)sourceWidth * sourceHeight > 20_000_000)
            throw new InvalidDataException("Video frame exceeds the preview pixel limit.");
        var scale = Math.Min(1d, (double)Math.Clamp(maxDimension, 1, 4096) / Math.Max(sourceWidth, sourceHeight));
        var width = Math.Max(1, (int)(sourceWidth * scale));
        var height = Math.Max(1, (int)(sourceHeight * scale));
        var bytes = checked(width * height * 4);
        var frame = FFmpegRuntime.Run("ffmpeg", ["-v", "error", "-nostdin", "-max_alloc", "134217728",
            "-filter_threads", "1", "-threads", "1", "-protocol_whitelist", "file,pipe", "-noautorotate",
            "-i", Path.GetFullPath(path), "-map", "0:v:0", "-frames:v", "1", "-an", "-sn", "-dn",
            "-vf", $"scale={width}:{height}", "-c:v", "rawvideo", "-pix_fmt", "rgba", "-threads", "1",
            "-f", "rawvideo", "pipe:1"], bytes);
        if (frame.Length != bytes) throw new InvalidDataException("FFmpeg returned an incomplete video frame.");
        return new(width, height, frame);
    }
}
