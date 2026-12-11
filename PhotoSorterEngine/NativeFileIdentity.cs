using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace PhotoSorterEngine;

// Narrow platform adapter for the file identity that System.IO does not expose.
// Never use timestamps or sizes to decide whether two paths refer to the same file.
internal static class NativeFileIdentity
{
    internal static string? Read(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                const uint readAttributes = 0x80, openExisting = 3;
                const uint backupSemantics = 0x02000000, openReparsePoint = 0x00200000;
                using var handle = CreateFileW(path, readAttributes, 7, IntPtr.Zero,
                    openExisting, backupSemantics | openReparsePoint, IntPtr.Zero);
                if (handle.IsInvalid) return null;
                if (GetFileInformationByHandleEx(handle, 18, out var id, (uint)Marshal.SizeOf<WindowsId>()))
                    return id.Low == 0 && id.High == 0 ? null : $"win:{id.Volume:X16}:{id.High:X16}{id.Low:X16}";
                if (GetFileInformationByHandle(handle, out var legacy))
                    return legacy.IndexHigh == 0 && legacy.IndexLow == 0 ? null :
                        $"win-legacy:{legacy.Volume:X8}:{legacy.IndexHigh:X8}{legacy.IndexLow:X8}";
                return null;
            }
            if (OperatingSystem.IsLinux())
            {
                // Linux statx is an architecture-independent 256-byte UAPI structure.
                const uint inode = 0x100;
                if (Statx(-100, path, 0x100, inode, out var s) == 0 && (s.Mask & inode) != 0 && s.Inode != 0)
                    return $"linux:{s.DeviceMajor:X8}:{s.DeviceMinor:X8}:{s.Inode:X16}";
            }
            if (OperatingSystem.IsMacOS())
            {
                // Darwin's 64-bit-inode stat ABI is 144 bytes on supported 64-bit architectures.
                DarwinStat s;
                var rc = RuntimeInformation.ProcessArchitecture == Architecture.X64
                    ? DarwinLstatInode64(path, out s) : DarwinLstat(path, out s);
                if (rc == 0 && s.Inode != 0) return $"mac:{s.Device:X8}:{s.Inode:X16}";
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Callers fail closed when a destructive duplicate action needs identity.
        }
        return null;
    }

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
    }
    [DllImport("libSystem.B.dylib", EntryPoint = "lstat$INODE64", SetLastError = true)]
    private static extern int DarwinLstatInode64([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinStat result);
    [DllImport("libSystem.B.dylib", EntryPoint = "lstat", SetLastError = true)]
    private static extern int DarwinLstat([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out DarwinStat result);
}
