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
        var frame = file.Video.GetNextFrame();
        return new(size.Width, size.Height, frame.Data.ToArray());
    }
}
