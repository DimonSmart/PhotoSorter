using FFMediaToolkit;
using System.Runtime.InteropServices;

namespace PhotoSorterEngine;

internal static class FFmpegRuntime
{
    private static readonly Lazy<bool> Configured = new(Configure);

    internal static void EnsureConfigured() => _ = Configured.Value;

    private static bool Configure()
    {
        var overridePath = Environment.GetEnvironmentVariable("PHOTOSORTER_FFMPEG_PATH");
        var rid = RuntimeInformation.RuntimeIdentifier;
        var architecture = RuntimeInformation.ProcessArchitecture;
        string folder;
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            if (!Path.IsPathFullyQualified(overridePath))
                throw new InvalidOperationException("PHOTOSORTER_FFMPEG_PATH must be an absolute directory path.");
            folder = overridePath;
        }
        else
        {
            folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg", rid);
            if (!Directory.Exists(folder) && OperatingSystem.IsWindows() && architecture == Architecture.X64)
                folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg");
        }

        string[] names = OperatingSystem.IsWindows()
            ? ["avcodec-59.dll", "avformat-59.dll", "avutil-57.dll", "swresample-4.dll", "swscale-6.dll"]
            : OperatingSystem.IsMacOS()
                ? ["libavcodec.59.dylib", "libavformat.59.dylib", "libavutil.57.dylib", "libswresample.4.dylib", "libswscale.6.dylib"]
                : OperatingSystem.IsLinux()
                    ? ["libavcodec.so.59", "libavformat.so.59", "libavutil.so.57", "libswresample.so.4", "libswscale.so.6"]
                    : throw new PlatformNotSupportedException($"FFmpeg is not configured for {rid}.");
        var missing = names.Where(name => !File.Exists(Path.Combine(folder, name))).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException($"FFmpeg 5 shared libraries for {rid} ({architecture}) are missing in '{folder}': {string.Join(", ", missing)}. Set PHOTOSORTER_FFMPEG_PATH to an absolute path containing compatible libraries.");

        FFmpegLoader.FFmpegPath = folder;
        return true;
    }
}
