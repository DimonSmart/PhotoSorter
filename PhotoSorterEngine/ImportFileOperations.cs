using System.IO.Abstractions;

namespace PhotoSorterEngine;

// All filesystem operations go through the injected abstraction. Paths are normalized separately.
internal sealed class ImportFileOperations(IFileSystem fs)
{
    internal static StringComparer PathComparer { get; } = OperatingSystem.IsLinux()
        ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    internal static bool Within(string root, string path)
    {
        if (PathComparer.Equals(root, path)) return true;
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        return path.Length > prefix.Length && PathComparer.Equals(path[..prefix.Length], prefix);
    }

    internal FileAttributes? Attributes(string path)
    {
        try { return fs.File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void EnsureSafe(string root, string path)
    {
        if (!Within(root, path)) throw new IOException("Path escapes selected root: " + path);
        var current = path;
        while (true)
        {
            if (Attributes(current) is FileAttributes attributes && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Symbolic link or reparse point: " + current);
            if (PathComparer.Equals(root, current)) break;
            current = Path.GetDirectoryName(current) ?? throw new IOException("Path has no parent.");
        }
    }

    internal FileSnapshot Snapshot(string path)
    {
        var info = fs.FileInfo.New(path);
        if (!info.Exists) throw new FileNotFoundException("File not found.", path);
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    internal bool Identical(string a, string b, CancellationToken token)
    {
        if (Snapshot(a).Length != Snapshot(b).Length) return false;
        using var left = fs.File.Open(a, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var right = fs.File.Open(b, FileMode.Open, FileAccess.Read, FileShare.Read);
        var x = new byte[128 * 1024];
        var y = new byte[x.Length];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var n = left.ReadAtLeast(x, x.Length, throwIfEndOfStream: false);
            var m = right.ReadAtLeast(y, y.Length, throwIfEndOfStream: false);
            if (n != m || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, m))) return false;
            if (n == 0) return true;
        }
    }

    internal static bool Recoverable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
