using FFMediaToolkit.Decoding;
using FFMediaToolkit.Graphics;

namespace PhotoSorterEngine;

public sealed record VideoPreviewFrame(int Width, int Height, byte[] Rgba);

public static class VideoPreview
{
    public static VideoPreviewFrame ReadFirstFrame(string path)
    {
        FFmpegRuntime.EnsureConfigured();
        using var file = MediaFile.Open(path, new MediaOptions { VideoPixelFormat = ImagePixelFormat.Rgba32 });
        var size = file.Video.Info.FrameSize;
        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > 20_000_000)
            throw new InvalidDataException("Video frame exceeds the preview pixel limit.");
        var frame = file.Video.GetNextFrame();
        return new(size.Width, size.Height, frame.Data.ToArray());
    }
}
