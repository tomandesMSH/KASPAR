using System.Globalization;
using System.Runtime.InteropServices;

namespace KASPAR.Services.Tweaks;

/// <param name="Skipped">Files Windows would not delete, mostly because a program has them open.</param>
internal sealed record CleanupResult(long Bytes, int Skipped);

/// <summary>One kind of file the Free Up Space tool can delete.</summary>
/// <param name="Suggested">Ticked from the start; false for files the user may still want.</param>
/// <param name="Measure">How many bytes <paramref name="Clean"/> would delete; changes nothing.</param>
internal sealed record CleanupArea(
    string Name, string Description, bool Suggested, Func<CancellationToken, long> Measure, Func<CleanupResult> Clean);

/// <summary>Finds and deletes files that Windows and programs leave behind. Only fixed, well-known folders are touched.</summary>
internal static class DiskCleanup
{
    // Links are neither followed nor deleted, because their target can be anywhere on the PC.
    private static readonly EnumerationOptions WithoutLinks = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public static IReadOnlyList<CleanupArea> Areas()
    {
        // Not Path.GetTempPath(): the TEMP variable may point to a folder that also holds the user's own files.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var reports = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "WER");
        return
        [
            Folders("Temporary files", "Left behind by programs, older than a day", true, TimeSpan.FromDays(1),
                Path.Combine(local, "Temp"), Path.Combine(windows, "Temp")),
            // A week, so an update that is waiting to be installed does not have to be downloaded again.
            Folders("Old update downloads", "Windows Update files older than a week", true, TimeSpan.FromDays(7),
                Path.Combine(windows, "SoftwareDistribution", "Download")),
            Folders("Crash reports", "Only useful for finding out why something crashed", false, TimeSpan.Zero,
                Path.Combine(local, "CrashDumps"), Path.Combine(windows, "Minidump"),
                Path.Combine(reports, "ReportArchive"), Path.Combine(reports, "ReportQueue")),
            new("Recycle Bin", "Files you deleted, on all drives. They cannot be restored afterwards", false,
                _ => RecycleBinSize(), EmptyRecycleBin),
        ];
    }

    private static CleanupArea Folders(string name, string description, bool suggested, TimeSpan minAge, params string[] folders) =>
        new(name, description, suggested,
            stop => Measure(folders, DateTime.UtcNow - minAge, stop),
            () => Clean(folders, DateTime.UtcNow - minAge));

    internal static long Measure(IEnumerable<string> folders, DateTime olderThanUtc, CancellationToken stop = default)
    {
        long bytes = 0;
        foreach (var file in folders.SelectMany(f => OldFiles(f, olderThanUtc)))
        {
            stop.ThrowIfCancellationRequested();
            bytes += Size(file);
        }
        return bytes;
    }

    /// <summary>Deletes the old files and then the old folders that are empty. The given folders themselves stay.</summary>
    internal static CleanupResult Clean(IEnumerable<string> folders, DateTime olderThanUtc)
    {
        long bytes = 0;
        var skipped = 0;
        foreach (var folder in folders.Where(IsUsable))
        {
            // Listed first, because deleting the files inside makes a folder look recently used.
            var subfolders = new DirectoryInfo(folder).EnumerateDirectories("*", WithoutLinks)
                .Where(d => IsOld(d, olderThanUtc)).Select(d => d.FullName).ToList();

            foreach (var file in OldFiles(folder, olderThanUtc))
            {
                var size = Size(file);
                if (TryDelete(file.Delete))
                {
                    bytes += size;
                }
                else
                {
                    skipped++;
                }
            }
            // The longest paths first, so a folder comes after everything inside it. One that is not empty stays.
            foreach (var subfolder in subfolders.OrderByDescending(d => d.Length))
            {
                TryDelete(() => Directory.Delete(subfolder, recursive: false));
            }
        }
        return new CleanupResult(bytes, skipped);
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["KB", "MB", "GB", "TB"];
        var size = bytes / 1024.0;
        var unit = 0;
        while (size >= 1000 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        var format = unit > 0 && size < 10 ? "0.0" : "0";
        return $"{size.ToString(format, CultureInfo.InvariantCulture)} {units[unit]}";
    }

    /// <summary>An empty path means that Windows does not know the folder; what is left of it would be relative.</summary>
    private static bool IsUsable(string folder) => Path.IsPathFullyQualified(folder) && Directory.Exists(folder);

    private static IEnumerable<FileInfo> OldFiles(string folder, DateTime olderThanUtc) =>
        IsUsable(folder)
            ? new DirectoryInfo(folder).EnumerateFiles("*", WithoutLinks).Where(f => IsOld(f, olderThanUtc))
            : [];

    /// <summary>Both times count: a file that was just unpacked keeps the old time of its last change.</summary>
    private static bool IsOld(FileSystemInfo entry, DateTime olderThanUtc) =>
        entry.LastWriteTimeUtc < olderThanUtc && entry.CreationTimeUtc < olderThanUtc;

    /// <summary>0 for a file that disappeared since it was listed.</summary>
    private static long Size(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static bool TryDelete(Action delete)
    {
        try
        {
            delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ─── Recycle Bin ────────────────────────────────────────────────────────

    private static long RecycleBinSize()
    {
        var info = new RecycleBinInfo { Size = Marshal.SizeOf<RecycleBinInfo>() };
        Marshal.ThrowExceptionForHR(SHQueryRecycleBin(null, ref info));
        return info.Bytes;
    }

    private static CleanupResult EmptyRecycleBin()
    {
        const uint silent = 0x1 | 0x2 | 0x4; // SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND
        var before = RecycleBinSize();
        if (before > 0)
        {
            Marshal.ThrowExceptionForHR(SHEmptyRecycleBin(0, null, silent));
        }
        return new CleanupResult(before, 0);
    }

    /// <summary>SHQUERYRBINFO. The first field is a DWORD, followed by padding only on 64-bit, which is what nint gives.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct RecycleBinInfo
    {
        public nint Size;
        public long Bytes;
        public long Items;
    }

    [DllImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? drive, ref RecycleBinInfo info);

    [DllImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(nint window, string? drive, uint flags);
}
