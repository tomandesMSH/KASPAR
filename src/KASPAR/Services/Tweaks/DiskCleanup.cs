using System.Globalization;
using System.Runtime.InteropServices;

namespace KASPAR.Services.Tweaks;

/// <param name="Skipped">Files Windows would not delete, mostly because a program has them open.</param>
internal sealed record CleanupResult(long Bytes, int Skipped);

/// <summary>A folder to clean, in two parts because KASPAR may clean the folders of a user without administrator rights.</summary>
/// <param name="Trusted">May be or contain a link, for example because Windows was told to keep the profiles on another drive.</param>
/// <param name="Below">The rest of the path, which that user can change. A link in it is not followed.</param>
internal sealed record CleanupFolder(string Trusted, string Below = "")
{
    public string Path => System.IO.Path.Combine(Trusted, Below);
}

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

    /// <summary>The areas for the user whose settings KASPAR changes; see <see cref="SignedInUser"/>.</summary>
    public static IReadOnlyList<CleanupArea> Areas() =>
        Areas(SignedInUser.Other?.Sid is { } sid ? (sid, SignedInUser.ProfileFolder(sid) ?? "") : null);

    /// <param name="other">The user whose personal files are meant; null for the account KASPAR runs as.</param>
    internal static IReadOnlyList<CleanupArea> Areas((string Sid, string Profile)? other)
    {
        // Not Path.GetTempPath(): the TEMP variable may point to a folder that also holds the user's own files.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var localLow = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");
        CleanupFolder Local(params string[] path) => Personal(local, "Local", path);
        CleanupFolder LocalLow(params string[] path) => Personal(localLow, "LocalLow", path);
        CleanupFolder Personal(string mine, string name, string[] path) => other is { } user
            ? new(user.Profile, Path.Combine(["AppData", name, .. path]))
            : new(Path.Combine([mine, .. path]));

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var reports = Path.Combine("Microsoft", "Windows", "WER");
        return
        [
            Folders("Temporary files", "Left behind by programs, older than a day", true, TimeSpan.FromDays(1),
                Local("Temp"), new(windows, "Temp")),
            // A week, so an update that is waiting to be installed does not have to be downloaded again.
            Folders("Old update downloads", "Windows Update files older than a week", true, TimeSpan.FromDays(7),
                new CleanupFolder(Path.Combine(windows, "SoftwareDistribution", "Download"))),
            Caches("Browser caches", "Copies of websites in Chrome, Edge, Brave, Vivaldi and Firefox. Close them first. You stay signed in",
                [.. BrowserCaches(Local)]),
            Caches("Graphics caches", "Made by games and the graphics driver. Games may load slower or stutter until they are made again",
                Local("D3DSCache"),
                Local("NVIDIA", "DXCache"), Local("NVIDIA", "GLCache"), LocalLow("NVIDIA", "PerDriverVersion", "DXCache"),
                Local("AMD", "DxCache"), Local("AMD", "DxcCache"), Local("AMD", "VkCache"),
                LocalLow("Intel", "ShaderCache")),
            Folders("Crash reports", "Only useful for finding out why something crashed", false, TimeSpan.Zero,
                Local("CrashDumps"), new(windows, "Minidump"),
                new(programData, Path.Combine(reports, "ReportArchive")), new(programData, Path.Combine(reports, "ReportQueue"))),
            other is { } owner
                // Windows can only empty the one of the account KASPAR runs as.
                ? Folders("Recycle Bin", RecycleBinText, false, TimeSpan.Zero, [.. RecycleBinsOf(owner.Sid)])
                : new("Recycle Bin", RecycleBinText, false, _ => RecycleBinSize(), EmptyRecycleBin),
        ];
    }

    private const string RecycleBinText = "Files you deleted, on all drives. They cannot be restored afterwards";

    private static CleanupArea Folders(
        string name, string description, bool suggested, TimeSpan minAge, params CleanupFolder[] folders) =>
        new(name, description, suggested,
            stop => Measure(folders, DateTime.UtcNow - minAge, stop),
            () => Clean(folders, DateTime.UtcNow - minAge));

    /// <summary>Not ticked from the start, because they make programs faster. The empty folders stay for programs that are running.</summary>
    private static CleanupArea Caches(string name, string description, params CleanupFolder[] folders) =>
        new(name, description, false,
            stop => Measure(folders, DateTime.UtcNow, stop),
            () => Clean(folders, DateTime.UtcNow, keepSubfolders: true));

    /// <summary>
    /// The cache of every profile of the browsers. Nothing else in a profile may be listed here: cookies, passwords,
    /// history and the data websites keep for offline use are next to it.
    /// </summary>
    internal static IEnumerable<CleanupFolder> BrowserCaches(Func<string[], CleanupFolder> local)
    {
        string[][] chromiumBrowsers =
        [
            ["Google", "Chrome", "User Data"],
            ["Microsoft", "Edge", "User Data"],
            ["BraveSoftware", "Brave-Browser", "User Data"],
            ["Vivaldi", "User Data"],
        ];
        foreach (var userData in chromiumBrowsers)
        {
            // Only profiles have this file; the other folders belong to the browser itself.
            foreach (var profile in Subfolders(local(userData)).Where(p => File.Exists(Path.Combine(p, "Preferences"))))
            {
                foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
                {
                    yield return local([.. userData, Path.GetFileName(profile), cache]);
                }
            }
        }

        string[] firefox = ["Mozilla", "Firefox", "Profiles"];
        foreach (var profile in Subfolders(local(firefox)))
        {
            yield return local([.. firefox, Path.GetFileName(profile), "cache2"]);
        }
    }

    private static string[] Subfolders(CleanupFolder folder)
    {
        try
        {
            return RealPath(folder) is null ? [] : Directory.GetDirectories(folder.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<CleanupFolder> RecycleBinsOf(string sid) => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
        .Select(d => new CleanupFolder(Path.Combine(d.Name, "$Recycle.Bin"), sid));

    internal static long Measure(IEnumerable<CleanupFolder> folders, DateTime olderThanUtc, CancellationToken stop = default)
    {
        long bytes = 0;
        foreach (var file in folders.Where(f => RealPath(f) is not null).SelectMany(f => OldFiles(f.Path, olderThanUtc)))
        {
            stop.ThrowIfCancellationRequested();
            bytes += Size(file);
        }
        return bytes;
    }

    /// <summary>Deletes the old files and then the old folders that are empty. The given folders themselves stay.</summary>
    internal static CleanupResult Clean(IEnumerable<CleanupFolder> folders, DateTime olderThanUtc, bool keepSubfolders = false)
    {
        long bytes = 0;
        var skipped = 0;
        foreach (var folder in folders)
        {
            if (RealPath(folder) is not { } realPath)
            {
                continue;
            }

            // Listed first, because deleting the files inside makes a folder look recently used.
            var subfolders = keepSubfolders ? [] : new DirectoryInfo(folder.Path).EnumerateDirectories("*", WithoutLinks)
                .Where(d => IsOld(d, olderThanUtc)).Select(d => d.FullName).ToList();

            foreach (var file in OldFiles(folder.Path, olderThanUtc))
            {
                var size = Size(file);
                if (SafeDelete.TryDelete(file.FullName, realPath))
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
                SafeDelete.TryDelete(subfolder, realPath);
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

    /// <summary>
    /// Where the folder really is. Null if it is missing, or if a link below <see cref="CleanupFolder.Trusted"/> leads
    /// somewhere else. An empty path means that Windows does not know the folder; what is left of it would be relative.
    /// </summary>
    private static string? RealPath(CleanupFolder folder) =>
        Path.IsPathFullyQualified(folder.Trusted) && Directory.Exists(folder.Path)
            && SafeDelete.FinalPath(folder.Trusted) is { } trusted && SafeDelete.FinalPath(folder.Path) is { } real
            && real.Equals(Path.Join(trusted, folder.Below), StringComparison.OrdinalIgnoreCase)
                ? real
                : null;

    /// <summary>Without the desktop.ini of the folder itself, which gives a Recycle Bin its icon and name.</summary>
    private static IEnumerable<FileInfo> OldFiles(string folder, DateTime olderThanUtc) =>
        new DirectoryInfo(folder).EnumerateFiles("*", WithoutLinks).Where(f => IsOld(f, olderThanUtc)
            && !(f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) && f.DirectoryName == folder));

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
