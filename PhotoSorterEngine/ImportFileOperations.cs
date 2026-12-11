using System.IO.Abstractions;
using System.Buffers;
using System.Collections.Concurrent;

namespace PhotoSorterEngine;

// All filesystem operations go through the injected abstraction. Paths are normalized separately.
internal sealed class InvalidImportPathException(string message) : IOException(message);

internal sealed class ImportFileOperations(IFileSystem fs, IFileIdentityProvider? provider = null)
{
    // Real paths are enumerated exactly once. Detect case behavior without writing probe files.
    private readonly ConcurrentDictionary<string, StringComparer> comparers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Root, string Directory), string> directoryKeys = new();
    private readonly IFileIdentityProvider? identities = provider ?? (fs is FileSystem ? new PhysicalFileIdentityProvider() : null);
    internal string? Identity(string path) => identities?.GetIdentity(path);
    internal void ResetComparers() { comparers.Clear(); directoryKeys.Clear(); }

    internal StringComparer ComparerFor(string root)
    {
        if (comparers.TryGetValue(root, out var cached)) return cached;
        if (!fs.Directory.Exists(root) && Path.GetDirectoryName(root) is string parent)
            return comparers[root] = ComparerFor(parent);
        if (identities?.IsCaseSensitive(root) is bool nativeCase)
            return comparers[root] = nativeCase ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var fallback = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        try
        {
            // Existing children tell us how THIS directory resolves names. Empty roots fall back
            // to testing the root's own name (then the platform default if no letters are present).
            foreach (var path in fs.Directory.EnumerateFileSystemEntries(root).Take(32).Append(root))
            {
                var name = Path.GetFileName(path);
                int index = name.IndexOfAny("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ".ToCharArray());
                if (index < 0) continue;
                char letter = name[index];
                char alternate = char.IsUpper(letter) ? char.ToLowerInvariant(letter) : char.ToUpperInvariant(letter);
                var other = Path.Combine(Path.GetDirectoryName(path)!, name[..index] + alternate + name[(index + 1)..]);
                if (Attributes(other) is null) { fallback = StringComparer.Ordinal; break; }
                var identity = Identity(path);
                if (identity is not null)
                {
                    fallback = identity == Identity(other) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
                    break;
                }
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { }
        comparers[root] = fallback;
        return fallback;
    }

    internal bool Within(string root, string path)
    {
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (string.Equals(root, path, StringComparison.Ordinal) || path.StartsWith(prefix, StringComparison.Ordinal)) return true;
        var comparer = StringComparer.OrdinalIgnoreCase;
        if (!comparer.Equals(root, path) && !(path.Length > prefix.Length && comparer.Equals(path[..prefix.Length], prefix))) return false;
        // Never mistake distinct case-sensitive sibling roots for the selected directory.
        var identity = Identity(root);
        return identity is not null && identity == Identity(path[..root.Length]);
    }

    // Keys normalize each segment using the rules of its actual parent, rather than assuming
    // every directory on a volume (or every volume on an OS) uses the same case semantics.
    internal string PathKey(string root, string path)
    {
        if (!Within(root, path)) return "outside:" + path;
        if (path.Length == root.Length) return "";
        var parent = Path.GetDirectoryName(path)!;
        var parentKey = directoryKeys.GetOrAdd((root, parent), k => PathKey(k.Root, k.Directory));
        var name = Path.GetFileName(path);
        if (ComparerFor(parent) == StringComparer.OrdinalIgnoreCase) name = name.ToUpperInvariant();
        return parentKey + "/" + name;
    }

    internal FileAttributes? Attributes(string path)
    {
        try { return fs.File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void EnsureSafe(string root, string path)
    {
        if (!Within(root, path)) throw new InvalidImportPathException("Path escapes selected root: " + path);
        var current = path;
        while (true)
        {
            if (Attributes(current) is FileAttributes attributes && attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidImportPathException("Symbolic link or reparse point: " + current);
            if (current.Length == root.Length && Within(root, current)) break;
            current = Path.GetDirectoryName(current) ?? throw new IOException("Path has no parent.");
        }
    }

    internal FileSnapshot Snapshot(string path)
    {
        var info = fs.FileInfo.New(path);
        if (!info.Exists) throw new FileNotFoundException("File not found.", path);
        var state = identities?.GetState(path);
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, state?.Identity, state?.ChangeStamp);
    }

    internal bool Identical(string a, string b, CancellationToken token)
    {
        if (Snapshot(a).Length != Snapshot(b).Length) return false;
        using var left = fs.File.Open(a, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var right = fs.File.Open(b, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Identical(left, right, token);
    }

    internal static bool Identical(Stream left, Stream right, CancellationToken token)
    {
        if (left.Length != right.Length) return false;
        var size = (int)Math.Clamp(left.Length, 1, 128 * 1024);
        var x = ArrayPool<byte>.Shared.Rent(size);
        var y = ArrayPool<byte>.Shared.Rent(size);
        try
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var n = left.ReadAtLeast(x.AsSpan(0, size), size, false);
                var m = right.ReadAtLeast(y.AsSpan(0, size), size, false);
                if (n != m || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, m))) return false;
                if (n == 0) return true;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(x);
            ArrayPool<byte>.Shared.Return(y);
        }
    }

    internal static bool Recoverable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
