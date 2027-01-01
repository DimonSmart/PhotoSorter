using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace PhotoSorterEngine;

// A native decoder failure must not terminate the importing application. Run only the
// explicitly selected bundled tools (or an absolute user-configured directory), with no shell.
internal static class FFmpegRuntime
{
    internal static string? ReadCreationTime(string path)
    {
        using var probe = Probe(path, "format_tags=creation_time");
        if (probe.RootElement.TryGetProperty("format", out var format) &&
            format.TryGetProperty("tags", out var tags) && tags.TryGetProperty("creation_time", out var date))
            return date.GetString();
        return null;
    }

    internal static (int Width, int Height) ReadSize(string path, CancellationToken token = default)
    {
        using var probe = Probe(path, "stream=width,height", token);
        var streams = probe.RootElement.GetProperty("streams");
        if (streams.GetArrayLength() == 0) throw new InvalidDataException("No video stream.");
        var stream = streams[0];
        return (stream.GetProperty("width").GetInt32(), stream.GetProperty("height").GetInt32());
    }

    private static JsonDocument Probe(string path, string entries, CancellationToken token = default)
        => JsonDocument.Parse(Run("ffprobe",
            ["-v", "error", "-max_alloc", "134217728", "-protocol_whitelist", "file",
             "-select_streams", "v:0", "-show_entries", entries, "-of", "json", "-i", Path.GetFullPath(path)],
            1024 * 1024, token));

    internal static byte[] Run(string program, string[] arguments, int outputLimit, CancellationToken token = default)
        => RunAsync(program, arguments, outputLimit, token).GetAwaiter().GetResult();

    private static async Task<byte[]> RunAsync(string program, string[] arguments, int outputLimit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var rid = RuntimeInformation.RuntimeIdentifier;
        var folder = Environment.GetEnvironmentVariable("PHOTOSORTER_FFMPEG_PATH");
        if (string.IsNullOrWhiteSpace(folder)) folder = Path.Combine(AppContext.BaseDirectory, "FFmpeg", rid);
        if (!Path.IsPathFullyQualified(folder))
            throw new InvalidOperationException("PHOTOSORTER_FFMPEG_PATH must be an absolute directory path.");
        var executable = Path.Combine(folder, OperatingSystem.IsWindows() ? program + ".exe" : program);
        if (!File.Exists(executable))
            throw new InvalidOperationException($"FFmpeg tool '{executable}' is missing for {rid}. Build the bundled tools with scripts/build-ffmpeg.sh or set PHOTOSORTER_FFMPEG_PATH.");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = folder
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {program}.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var stdout = ReadBoundedAsync(process.StandardOutput.BaseStream, outputLimit, timeout.Token);
        var stderr = ReadBoundedAsync(process.StandardError.BaseStream, 64 * 1024, timeout.Token);
        var exited = process.WaitForExitAsync(timeout.Token);
        try
        {
            // Observe reader failures immediately: an excessive producer may otherwise
            // block on a full pipe until its deadline.
            var pending = new List<Task> { stdout, stderr, exited };
            while (pending.Count != 0)
            {
                var done = await Task.WhenAny(pending).WaitAsync(timeout.Token).ConfigureAwait(false);
                await done.ConfigureAwait(false);
                pending.Remove(done);
            }
            if (process.ExitCode != 0)
                throw new InvalidDataException($"{program} failed ({process.ExitCode}): {Encoding.UTF8.GetString(await stderr.ConfigureAwait(false)).Trim()}");
            return await stdout.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception killError) when (killError is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            timeout.Cancel();
            try { await Task.WhenAll(stdout, stderr, exited).ConfigureAwait(false); } catch { }
            token.ThrowIfCancellationRequested();
            if (ex is OperationCanceledException) throw new TimeoutException($"{program} exceeded the media processing time limit.", ex);
            throw;
        }
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken token)
    {
        using var result = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) return result.ToArray();
            if (result.Length + read > limit) throw new InvalidDataException("FFmpeg output exceeded its configured limit.");
            result.Write(buffer, 0, read);
        }
    }
}
