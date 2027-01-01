using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// Deletes a file only where it is expected. KASPAR has administrator rights, but other users can write to some of the
/// folders it cleans and could replace a folder with a link to C:\Windows between listing a file and deleting it.
/// Deleting by path would follow that link, so the file is opened first and Windows is asked where it really is.
/// </summary>
internal static class SafeDelete
{
    /// <summary>Where a file or folder really is, with all links followed; null if it cannot be opened.</summary>
    public static string? FinalPath(string path)
    {
        using var handle = Open(path, ReadAttributes, BackupSemantics);
        return handle.IsInvalid ? null : FinalPath(handle);
    }

    /// <summary>Deletes a file or an empty folder. False if it is in use, or not inside <paramref name="folder"/>.</summary>
    /// <param name="folder">From <see cref="FinalPath(string)"/>.</param>
    public static bool TryDelete(string path, string folder)
    {
        using var handle = Open(path, Delete | ReadAttributes, BackupSemantics | OpenReparsePoint);
        if (handle.IsInvalid || FinalPath(handle) is not { } real
            || !real.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // The same as DeleteFile does, but also for read-only files. Some drives, such as USB sticks, know only the old way.
        var flags = 0x1 | 0x2 | 0x10; // FILE_DISPOSITION_DELETE | _POSIX_SEMANTICS | _IGNORE_READONLY_ATTRIBUTE
        byte delete = 1;
        return SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(int))
            || SetFileInformationByHandle(handle, FileDispositionInfo, ref delete, sizeof(byte));
    }

    private static SafeFileHandle Open(string path, uint access, uint flags)
    {
        const uint shareAll = 0x1 | 0x2 | 0x4, openExisting = 3;
        // Without the prefix Windows refuses paths longer than 260 characters.
        var full = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        return CreateFile(full, access, shareAll, 0, openExisting, flags, 0);
    }

    private static string? FinalPath(SafeFileHandle handle)
    {
        var buffer = new char[32_768]; // the longest path Windows has
        var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
    }

    private const uint Delete = 0x0001_0000, ReadAttributes = 0x80;
    private const uint BackupSemantics = 0x0200_0000, OpenReparsePoint = 0x0020_0000; // the first one is needed for folders
    private const int FileDispositionInfo = 4, FileDispositionInfoEx = 21;

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref int info, int size);

    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte info, int size);
}
