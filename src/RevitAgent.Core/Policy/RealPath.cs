using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RevitAgent.Core.Policy;

/// <summary>
/// Where a path really leads, for guards that protect a folder: junctions, symbolic links, short names and loopback
/// shares must not be able to disguise it. Hard links are not detected.
/// </summary>
public static class RealPath
{
    /// <summary>
    /// The real path of <paramref name="path"/>; parts that do not exist yet are appended to the deepest existing parent.
    /// Null when it cannot be resolved (broken link, no access): a guard must then refuse.
    /// </summary>
    public static string? Resolve(string path)
    {
        var existing = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var missing = new Stack<string>();
        while (!Exists(existing) && Path.GetDirectoryName(existing) is { } parent)
        {
            missing.Push(Path.GetFileName(existing));
            existing = parent;
        }

        using var handle = Open(existing);
        if (handle.IsInvalid)
        {
            return null;
        }

        var buffer = new char[32768];
        var length = GetFinalPathNameByHandle(handle, buffer, buffer.Length, 0);
        if (length <= 0 || length >= buffer.Length)
        {
            return null;
        }

        var real = new string(buffer, 0, length);
        real = real.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + real[8..]
            : real.StartsWith(@"\\?\", StringComparison.Ordinal) ? real[4..]
            : real;
        return missing.Aggregate(real, Path.Combine);
    }

    /// <summary>True when <paramref name="path"/> really is <paramref name="dir"/> or lies inside it; false when either cannot be resolved.</summary>
    public static bool IsInside(string path, string dir)
    {
        if (Resolve(path) is not { } real || Resolve(dir) is not { } root)
        {
            return false;
        }

        root = Path.TrimEndingDirectorySeparator(root);
        var rootId = Identity(root);
        for (string? p = real; p is not null; p = Path.GetDirectoryName(p))
        {
            // The identity also catches another name of the same folder, such as \\localhost\C$\...
            if (string.Equals(p, root, StringComparison.OrdinalIgnoreCase) || (rootId is not null && Identity(p) == rootId))
            {
                return true;
            }
        }

        return false;
    }

    private static (uint Volume, uint High, uint Low)? Identity(string path)
    {
        using var handle = Open(path);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var info)
            ? (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow)
            : null;
    }

    // The link itself counts as existing, so that a broken link is not mistaken for a new name.
    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // something is there that cannot be read: Open decides
        }
    }

    // No access rights are requested, so a file another process holds open can still be identified; links are followed.
    private static SafeFileHandle Open(string path) =>
        CreateFile(Extended(path), 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero);

    // Without the prefix CreateFileW takes no path of more than 259 characters.
    private static string Extended(string fullPath) =>
        fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal) ? fullPath
        : fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..]
        : @"\\?\" + fullPath;

    private const int BackupSemantics = 0x02000000; // required to open a folder

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created;
        public System.Runtime.InteropServices.ComTypes.FILETIME Accessed;
        public System.Runtime.InteropServices.ComTypes.FILETIME Written;
        public uint VolumeSerialNumber;
        public uint SizeHigh;
        public uint SizeLow;
        public uint Links;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr security, FileMode mode, int flags, IntPtr template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int size, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
}
