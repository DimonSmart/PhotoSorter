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
            ? ["avcodec-60.dll", "avformat-60.dll", "avutil-58.dll", "swresample-4.dll", "swscale-7.dll"]
            : OperatingSystem.IsMacOS()
                ? ["libavcodec.60.dylib", "libavformat.60.dylib", "libavutil.58.dylib", "libswresample.4.dylib", "libswscale.7.dylib"]
                : OperatingSystem.IsLinux()
                    ? ["libavcodec.so.60", "libavformat.so.60", "libavutil.so.58", "libswresample.so.4", "libswscale.so.7"]
                    : throw new PlatformNotSupportedException($"FFmpeg is not configured for {rid}.");
        var missing = names.Where(name => !File.Exists(Path.Combine(folder, name))).ToArray();
        if (missing.Length != 0)
            throw new InvalidOperationException($"FFmpeg 6 shared libraries for {rid} ({architecture}) are missing in '{folder}': {string.Join(", ", missing)}. Set PHOTOSORTER_FFMPEG_PATH to an absolute path containing compatible libraries, or build the pinned shared libraries with scripts/build-ffmpeg.sh before building.");

        FFmpegLoader.FFmpegPath = folder;
        return true;
    }
}
