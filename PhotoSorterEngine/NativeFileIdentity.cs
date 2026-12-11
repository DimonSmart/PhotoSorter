using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PhotoSorterEngine;

public sealed record FileIdentityState(string? Identity, string? ChangeStamp);

public interface IFileIdentityProvider
{
    string? GetIdentity(string path);
    bool? IsCaseSensitive(string directory) => null;
    FileIdentityState GetState(string path) => new(GetIdentity(path), null);
}

public sealed class PhysicalFileIdentityProvider : IFileIdentityProvider
{
    public string? GetIdentity(string path) => NativeFileIdentity.Read(path).Identity;
    public FileIdentityState GetState(string path) => NativeFileIdentity.Read(path);
    public bool? IsCaseSensitive(string directory) => NativeFileIdentity.IsCaseSensitive(directory);
}

// Narrow platform adapter for the file identity that System.IO does not expose.
// Never use timestamps or sizes to decide whether two paths refer to the same file.
internal static class NativeFileIdentity
{
    internal static FileIdentityState Read(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                const uint readAttributes = 0x80, openExisting = 3;
                const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
                using var handle = CreateFileW(path, readAttributes, 7, IntPtr.Zero,
                    openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid) return new(null, null);
                string? change = GetBasicInfo(handle, 0, out var basic, (uint)Marshal.SizeOf<WindowsBasicInfo>())
                    ? basic.Change.ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
                if (GetFileInformationByHandleEx(handle, 18, out var id, (uint)Marshal.SizeOf<WindowsId>()))
                    return new(id.Low == 0 && id.High == 0 ? null : $"win:{id.Volume:X16}:{id.High:X16}{id.Low:X16}", change);
                if (GetFileInformationByHandle(handle, out var legacy))
                    return new(legacy.IndexHigh == 0 && legacy.IndexLow == 0 ? null :
                        $"win-legacy:{legacy.Volume:X8}:{legacy.IndexHigh:X8}{legacy.IndexLow:X8}", change);
                return new(null, change);
            }
            if (OperatingSystem.IsLinux())
            {
                // Linux statx is an architecture-independent 256-byte UAPI structure.
                const uint inode = 0x100, ctime = 0x80;
                if (Statx(-100, path, 0x100, inode | ctime, out var s) == 0)
                    return new((s.Mask & inode) != 0 && s.Inode != 0 ? $"linux:{s.DeviceMajor:X8}:{s.DeviceMinor:X8}:{s.Inode:X16}" : null,
                        (s.Mask & ctime) != 0 ? $"{s.ChangeSeconds}:{s.ChangeNanos}" : null);
            }
            if (OperatingSystem.IsMacOS())
            {
                // Darwin's 64-bit-inode stat ABI is 144 bytes on supported 64-bit architectures.
                DarwinStat s;
                var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64
                    ? DarwinLstatInode64(path, out s) : DarwinLstat(path, out s);
                if (rc == 0 && s.Inode != 0) return new($"mac:{s.Device:X8}:{s.Inode:X16}", $"{s.ChangeSeconds}:{s.ChangeNanos}");
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Callers fail closed when a destructive duplicate action needs identity.
        }
        return new(null, null);
    }

    internal static bool? IsCaseSensitive(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var handle = CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                if (!handle.IsInvalid && GetCaseSensitiveInfo(handle, 23, out var flags, sizeof(uint)))
                    return (flags & 1) != 0;
            }
            if (OperatingSystem.IsMacOS())
            {
                var value = DarwinPathConf(path, 11); // _PC_CASE_SENSITIVE, <sys/unistd.h>
                if (value is 0 or 1) return value == 1;
            }
            if (OperatingSystem.IsLinux())
            {
                // FAT, exFAT, NTFS and SMB commonly resolve names case-insensitively.
                // For ordinary Linux filesystems first inspect per-directory casefold flags.
                if (LinuxStatFs(path, out var stat) == 0 && stat.Type is 0x4d44 or 0x2011bab0) return false;
                int fd = LinuxOpen(path, 0x90000); // O_RDONLY | O_DIRECTORY | O_CLOEXEC
                if (fd >= 0)
                {
                    using var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
                    if (LinuxGetFlags(handle, IntPtr.Size == 8 ? 0x80086601u : 0x80046601u, out var flags) == 0 &&
                        (flags & 0x40000000) != 0) return false;
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // Fall back to read-only name probes.
        }
        return null;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCaseSensitiveInfo(SafeFileHandle file, int infoClass, out uint flags, uint size);

    [DllImport("libSystem.B.dylib", EntryPoint = "pathconf", SetLastError = true)]
    private static extern long DarwinPathConf([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int name);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxFs { [FieldOffset(0)] public nint Type; }
    [DllImport("libc", EntryPoint = "statfs", SetLastError = true)]
    private static extern int LinuxStatFs([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out LinuxFs stat);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int LinuxOpen([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static extern int LinuxGetFlags(SafeFileHandle fd, nuint request, out long flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBasicInfo { public long Creation, Access, Write, Change; public uint Attributes; }
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetBasicInfo(SafeFileHandle file, int infoClass, out WindowsBasicInfo result, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsId { public ulong Volume, Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LegacyWindowsId
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass,
        out WindowsId result, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out LegacyWindowsId result);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct LinuxStatx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanos;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        int flags, uint mask, out LinuxStatx result);

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStat
    {
        [FieldOffset(0)] public uint Device;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(64)] public long ChangeSeconds;
        [FieldOffset(72)] public long ChangeNanos;
    }
    [DllImport("libSystem.B.dylib", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern int DarwinLstatInode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinStat result);
    [DllImport("libSystem.B.dylib", EntryPoint = "lstat", SetLastError = true)]
    private static extern int DarwinLstat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinStat result);
}
