using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace KASPAR.Services.Tweaks;

/// <summary>A folder that was looked at. The numbers include everything below it.</summary>
/// <param name="name">For the folder the search began with, its whole path.</param>
internal sealed class SpaceFolder(string name, SpaceFolder? parent)
{
    public string Name => name;
    public SpaceFolder? Parent => parent;
    public long Size { get; set; }
    public long Files { get; set; }

    /// <summary>How many folders Windows does not let anybody read, so their size is missing here.</summary>
    public int Unreadable { get; set; }

    public List<SpaceFolder> Folders { get; } = [];

    /// <summary>Only the big ones. A PC can have millions of files, and nobody looks for the small ones here.</summary>
    public List<(string Name, long Size)> BigFiles { get; } = [];

    // Not saved for every folder, because the paths would take more memory than everything else.
    public string Path => parent is null ? name : System.IO.Path.Combine(parent.Path, name);
}

/// <param name="Folder">Null for a file, and for the rest that is not listed one by one.</param>
/// <param name="Path">Null for that rest.</param>
internal sealed record SpaceEntry(string Name, long Size, string? Path, SpaceFolder? Folder = null);

/// <summary>Adds up how much space every folder takes. Only reads names and sizes, never the files, and changes nothing.</summary>
internal static class SpaceUsage
{
    /// <summary>From this size on a file is listed by itself.</summary>
    private const long BigFile = 1024 * 1024;

    // Nothing is skipped here: hidden and system files take space too.
    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    private readonly record struct Found(string Name, long Size, FileAttributes Attributes, bool IsFolder);

    /// <param name="progress">Gets the size and the number of the files so far, a few times per second.</param>
    public static SpaceFolder Scan(
        string root, Action<long, long>? progress = null, CancellationToken stop = default, long bigFile = BigFile)
    {
        var top = new SpaceFolder(root, null);
        // A list instead of a method that calls itself, because folders can be nested thousands deep.
        var all = new List<SpaceFolder> { top };
        long bytes = 0, files = 0, lastReport = Environment.TickCount64;
        for (var i = 0; i < all.Count; i++)
        {
            stop.ThrowIfCancellationRequested();
            var folder = all[i];
            var path = folder.Path;
            try
            {
                foreach (var found in new FileSystemEnumerable<Found>(path, ToFound, Everything))
                {
                    if (found.IsFolder)
                    {
                        if (IsElsewhere(Path.Combine(path, found.Name), found.Attributes))
                        {
                            continue;
                        }
                        var subfolder = new SpaceFolder(found.Name, folder);
                        folder.Folders.Add(subfolder);
                        all.Add(subfolder);
                        continue;
                    }

                    var size = SizeOnDrive(path, found);
                    folder.Size += size;
                    folder.Files++;
                    if (size >= bigFile)
                    {
                        folder.BigFiles.Add((found.Name, size));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i > 0)
            {
                // Also a folder that was deleted in the meantime; only the first one has to be there.
                folder.Unreadable++;
            }

            bytes += folder.Size;
            files += folder.Files;
            if (progress is not null && Environment.TickCount64 - lastReport >= 250)
            {
                lastReport = Environment.TickCount64;
                progress(bytes, files);
            }
        }

        // Every folder comes after the one it is in, so going backwards each is complete before it is added.
        for (var i = all.Count - 1; i > 0; i--)
        {
            var folder = all[i];
            folder.Parent!.Size += folder.Size;
            folder.Parent.Files += folder.Files;
            folder.Parent.Unreadable += folder.Unreadable;
        }
        return top;
    }

    /// <summary>What takes the most space in a folder, the largest first, and last the rest in one line.</summary>
    public static IReadOnlyList<SpaceEntry> Entries(SpaceFolder folder, int count)
    {
        var path = folder.Path;
        var entries = folder.Folders.Where(f => f.Size > 0)
            .Select(f => new SpaceEntry(f.Name, f.Size, Path.Combine(path, f.Name), f))
            .Concat(folder.BigFiles.Select(f => new SpaceEntry(f.Name, f.Size, Path.Combine(path, f.Name))))
            .OrderByDescending(e => e.Size).Take(count).ToList();
        var rest = folder.Size - entries.Sum(e => e.Size);
        if (rest > 0)
        {
            entries.Add(new SpaceEntry(entries.Count > 0 ? "Everything else" : "Small files", rest, null));
        }
        return entries;
    }

    /// <summary>The largest files in a folder and everything below it.</summary>
    public static IReadOnlyList<SpaceEntry> LargestFiles(SpaceFolder folder, int count)
    {
        var largest = new PriorityQueue<(SpaceFolder Folder, string Name), long>();
        var open = new Stack<SpaceFolder>([folder]);
        while (open.TryPop(out var current))
        {
            foreach (var (name, size) in current.BigFiles)
            {
                largest.Enqueue((current, name), size);
                if (largest.Count > count)
                {
                    largest.Dequeue(); // the smallest one
                }
            }
            current.Folders.ForEach(open.Push);
        }

        var entries = new List<SpaceEntry>();
        while (largest.TryDequeue(out var file, out var size))
        {
            entries.Add(new SpaceEntry(file.Name, size, Path.Combine(file.Folder.Path, file.Name)));
        }
        entries.Reverse();
        return entries;
    }

    /// <summary>What a well-known file or folder is and how to make it smaller, or null.</summary>
    public static string? Explain(string path)
    {
        var name = path[(path.LastIndexOf('\\') + 1)..].ToLowerInvariant();
        if (name.EndsWith(".vhdx") || name.EndsWith(".vhd"))
        {
            return "A virtual drive, for example of WSL, Docker or Hyper-V. It does not shrink by itself when files in it are deleted.";
        }
        if (name.EndsWith(".pst"))
        {
            return "Mails of Outlook, maybe the only copy.";
        }

        var parts = path.ToLowerInvariant().Split('\\', StringSplitOptions.RemoveEmptyEntries);
        // The names mean something only at their usual place, right below the drive.
        return string.Join('\\', parts.Skip(1)) switch
        {
            "pagefile.sys" or "swapfile.sys" => "Extra memory for Windows, which also chooses the size. Leave it alone.",
            "hiberfil.sys" => "For hibernation and Fast Startup. The command powercfg /h off removes it and turns both off.",
            "$recycle.bin" => "Files you deleted. Free Up Space can empty it.",
            "system volume information" => "Restore points and other data of Windows. System Protection in Windows sets how much they may take.",
            "windows" => "Smaller than it looks, because Windows lists many files twice. Do not delete anything in it by hand.",
            @"windows\winsxs" => "Parts of Windows, mostly listed twice. Do not delete them. Windows removes old ones by itself.",
            @"windows\installer" => "Needed to update and uninstall programs. Do not delete it.",
            @"windows\softwaredistribution" or @"windows\temp" => "Free Up Space can delete what is no longer needed.",
            @"windows\memory.dmp" => "Written at a blue screen. Only useful for finding out why it happened.",
            "windows.old" => "Your previous Windows. Remove it in Settings, System, Storage, Temporary files. You cannot go back to it then.",
            "program files" or "program files (x86)" => "Your programs. Uninstall them instead of deleting their folders.",
            @"program files\windowsapps" => "Apps from the Store. Remove them with Uninstall Apps.",
            @"programdata\package cache" => "Needed to repair and uninstall programs. Do not delete it.",
            _ when parts is [_, "users", _, "appdata"] => "Settings and data of your programs. Free Up Space can delete the caches in it.",
            _ => null,
        };
    }

    private static Found ToFound(ref FileSystemEntry entry) =>
        new(entry.FileName.ToString(), entry.IsDirectory ? 0 : entry.Length, entry.Attributes, entry.IsDirectory);

    // ─── Windows ────────────────────────────────────────────────────────────

    // OneDrive and others show files that are only on the internet. FileAttributes has no names for the last two.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x4_0000, RecallOnDataAccess = (FileAttributes)0x40_0000;
    private const FileAttributes OnlyOnline = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    /// <summary>
    /// True for a link to another folder, whose files would be counted twice, and for a folder that is only on the
    /// internet, which Windows would download the list of. Folders of OneDrive look like links but are none.
    /// </summary>
    private static bool IsElsewhere(string path, FileAttributes attributes)
    {
        if ((attributes & RecallOnOpen) != 0)
        {
            return true;
        }
        if ((attributes & FileAttributes.ReparsePoint) == 0)
        {
            return false;
        }

        const int reparseTag = 36; // dwReserved0 in WIN32_FIND_DATAW
        const uint nameSurrogate = 0x2000_0000; // set in the tag of everything that stands for another place
        var data = new byte[592];
        var find = FindFirstFile(LongPath(path), data);
        if (find == -1)
        {
            return true;
        }
        FindClose(find);
        return (BitConverter.ToUInt32(data, reparseTag) & nameSurrogate) != 0;
    }

    /// <summary>Compressed files and those with gaps take less space than their length says.</summary>
    private static long SizeOnDrive(string folder, Found file)
    {
        if ((file.Attributes & OnlyOnline) != 0)
        {
            return 0;
        }
        if ((file.Attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) == 0)
        {
            return file.Size;
        }

        var low = GetCompressedFileSize(LongPath(Path.Combine(folder, file.Name)), out var high);
        // This value is also a valid lower half, but then the length is right to within a few bytes or the file is huge.
        return low == uint.MaxValue ? file.Size : ((long)high << 32) | low;
    }

    /// <summary>Without the prefix Windows refuses paths longer than 260 characters.</summary>
    private static string LongPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode)]
    private static extern nint FindFirstFile(string path, [Out] byte[] data);

    [DllImport("kernel32.dll")]
    private static extern bool FindClose(nint find);

    [DllImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", CharSet = CharSet.Unicode)]
    private static extern uint GetCompressedFileSize(string path, out uint high);
}
