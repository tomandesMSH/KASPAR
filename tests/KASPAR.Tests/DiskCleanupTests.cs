using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class DiskCleanupTests : IDisposable
{
    private static readonly DateTime Yesterday = DateTime.UtcNow.AddDays(-1);

    private readonly string _root = Directory.CreateTempSubdirectory("kaspar").FullName;
    private string Folder => Path.Combine(_root, "Temp");

    public DiskCleanupTests() => Directory.CreateDirectory(Folder);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Create(string path, int size, int daysOld)
    {
        // With the separators of the system, as Windows lists files: SafeDelete does not take others.
        var file = Path.GetFullPath(Path.Combine(_root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[size]);
        Age(new FileInfo(file), daysOld);
        return file;
    }

    private static void Age(FileSystemInfo entry, int days)
    {
        entry.CreationTimeUtc = DateTime.UtcNow.AddDays(-days);
        entry.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-days);
    }

    [Fact]
    public void Measures_and_deletes_only_old_files()
    {
        var old = Create("Temp/old.tmp", 1000, daysOld: 3);
        var nested = Create("Temp/setup/files/a.bin", 500, daysOld: 3);
        var recent = Create("Temp/new.tmp", 70, daysOld: 0);
        var outside = Create("other.txt", 9, daysOld: 3);

        Assert.Equal(1500, DiskCleanup.Measure([new(Folder)], Yesterday));
        Assert.True(File.Exists(old), "Measuring must not delete anything.");

        Assert.Equal(new CleanupResult(1500, 0), DiskCleanup.Clean([new(Folder)], Yesterday));
        Assert.False(File.Exists(old));
        Assert.False(File.Exists(nested));
        Assert.True(File.Exists(recent));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Removes_old_folders_that_are_empty_and_keeps_the_others()
    {
        Create("Temp/setup/files/a.bin", 1, daysOld: 3);
        Create("Temp/mixed/old.bin", 1, daysOld: 3);
        Create("Temp/mixed/new.bin", 1, daysOld: 0);
        Directory.CreateDirectory(Path.Combine(Folder, "fresh"));
        foreach (var name in new[] { "setup/files", "setup", "mixed" })
        {
            Age(new DirectoryInfo(Path.Combine(Folder, name)), 3);
        }

        DiskCleanup.Clean([new(Folder)], Yesterday);

        Assert.Equal(["fresh", "mixed"], new DirectoryInfo(Folder).GetDirectories().Select(d => d.Name).Order());
        Assert.True(File.Exists(Path.Combine(Folder, "mixed", "new.bin")));
    }

    /// <summary>The target of a link can be the user's documents.</summary>
    [Fact]
    public void Does_not_follow_links()
    {
        var document = Create("Documents/letter.txt", 10, daysOld: 3);
        if (!TryLink(Path.Combine(Folder, "link"), "Documents"))
        {
            return;
        }

        Assert.Equal(0, DiskCleanup.Measure([new(Folder)], DateTime.UtcNow.AddDays(1)));
        DiskCleanup.Clean([new(Folder)], DateTime.UtcNow.AddDays(1));

        Assert.True(File.Exists(document));
        Assert.True(Directory.Exists(Path.Combine(Folder, "link")));
    }

    [Fact]
    public void Ignores_folders_that_are_missing_or_not_a_full_path()
    {
        CleanupFolder[] folders = [new(Path.Combine(_root, "missing")), new(_root, "missing"), new("Temp"), new(""), new("", "Temp")];
        Assert.Equal(0, DiskCleanup.Measure(folders, DateTime.UtcNow));
        Assert.Equal(new CleanupResult(0, 0), DiskCleanup.Clean(folders, DateTime.UtcNow));
    }

    [Fact]
    public void Stops_measuring_when_the_dialog_is_closed()
    {
        Create("Temp/old.tmp", 1, daysOld: 3);
        Assert.Throws<OperationCanceledException>(
            () => DiskCleanup.Measure([new(Folder)], Yesterday, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(700, "1 KB")]
    [InlineData(1_500_000, "1.4 MB")]
    [InlineData(1_020_000_000, "973 MB")]
    [InlineData(1_050_000_000, "1.0 GB")]
    [InlineData(256_000_000_000, "238 GB")]
    public void Sizes_are_short(long bytes, string expected) => Assert.Equal(expected, DiskCleanup.FormatSize(bytes));

    /// <summary>A user without administrator rights could otherwise make KASPAR delete files of Windows.</summary>
    [Fact]
    public void Does_not_clean_a_folder_that_was_replaced_with_a_link()
    {
        var document = Create("Documents/letter.txt", 10, daysOld: 3);
        var link = Path.Combine(_root, "Profile");
        if (!TryLink(link, "Documents"))
        {
            return;
        }

        CleanupFolder[] replaced = [new(_root, "Profile")];
        Assert.Equal(0, DiskCleanup.Measure(replaced, Yesterday));
        Assert.Equal(new CleanupResult(0, 0), DiskCleanup.Clean(replaced, Yesterday));
        Assert.True(File.Exists(document));

        // The administrator's own link is fine, for example a profile that was moved to another drive.
        Assert.Equal(10, DiskCleanup.Measure([new(link)], Yesterday));
        Assert.Equal(new CleanupResult(10, 0), DiskCleanup.Clean([new(link)], Yesterday));
        Assert.False(File.Exists(document));
    }

    /// <summary>The same, but the link appears after the files were listed.</summary>
    [Fact]
    public void Deletes_a_file_only_inside_its_folder()
    {
        var document = Create("Documents/letter.txt", 10, daysOld: 3);
        var inside = Create("Temp/a.tmp", 10, daysOld: 3);
        var folder = SafeDelete.FinalPath(Folder)!;
        if (TryLink(Path.Combine(Folder, "sub"), "Documents"))
        {
            Assert.False(SafeDelete.TryDelete(Path.Combine(Folder, "sub", "letter.txt"), folder));
        }
        Assert.False(SafeDelete.TryDelete(document, folder));
        Assert.True(File.Exists(document));

        Assert.True(SafeDelete.TryDelete(inside, folder));
        Assert.False(File.Exists(inside));
        Assert.False(SafeDelete.TryDelete(inside, folder));
    }

    /// <summary>Such files are common in folders that Git made.</summary>
    [Fact]
    public void Deletes_read_only_files()
    {
        var file = Create("Temp/a.tmp", 10, daysOld: 3);
        File.SetAttributes(file, FileAttributes.ReadOnly);
        Assert.Equal(new CleanupResult(10, 0), DiskCleanup.Clean([new(Folder)], Yesterday));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Leaves_files_in_use()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Other systems delete them.
        }
        var file = Create("Temp/a.tmp", 10, daysOld: 3);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(new CleanupResult(0, 1), DiskCleanup.Clean([new(Folder)], Yesterday));
        }
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Browser_caches_leave_everything_else_in_a_profile()
    {
        string[] caches =
        [
            Create("Google/Chrome/User Data/Default/Cache/Cache_Data/f_1", 1, daysOld: 1),
            Create("Google/Chrome/User Data/Profile 2/Code Cache/js/a", 2, daysOld: 1),
            Create("Microsoft/Edge/User Data/Default/GPUCache/data_1", 4, daysOld: 1),
            Create("Mozilla/Firefox/Profiles/x1.default/cache2/entries/A", 8, daysOld: 1),
        ];
        string[] kept =
        [
            Create("Google/Chrome/User Data/Default/Preferences", 16, daysOld: 1),
            Create("Google/Chrome/User Data/Default/Network/Cookies", 16, daysOld: 1),
            Create("Google/Chrome/User Data/Default/Service Worker/CacheStorage/a", 16, daysOld: 1),
            Create("Google/Chrome/User Data/Profile 2/Preferences", 16, daysOld: 1),
            Create("Google/Chrome/User Data/Other/Cache/a", 16, daysOld: 1), // not a profile
            Create("Microsoft/Edge/User Data/Default/Preferences", 16, daysOld: 1),
            Create("Mozilla/Firefox/Profiles/x1.default/startupCache/a", 16, daysOld: 1),
        ];

        var folders = DiskCleanup.BrowserCaches(path => new(_root, Path.Combine(path))).ToList();
        Assert.Equal(15, DiskCleanup.Measure(folders, DateTime.UtcNow));
        Assert.Equal(new CleanupResult(15, 0), DiskCleanup.Clean(folders, DateTime.UtcNow, keepSubfolders: true));

        Assert.All(caches, file => Assert.False(File.Exists(file), file));
        Assert.All(kept, file => Assert.True(File.Exists(file), file));
        // A browser that is running goes on writing to it.
        Assert.True(Directory.Exists(Path.GetDirectoryName(caches[0])));
    }

    [Fact]
    public void The_Recycle_Bin_keeps_its_own_desktop_ini()
    {
        var own = Create("Bin/S-1/desktop.ini", 1, daysOld: 3);
        var deleted = Create("Bin/S-1/$R1/desktop.ini", 2, daysOld: 3);
        CleanupFolder[] bin = [new(Path.Combine(_root, "Bin"), "S-1")];

        Assert.Equal(2, DiskCleanup.Measure(bin, DateTime.UtcNow));
        DiskCleanup.Clean(bin, DateTime.UtcNow);
        Assert.True(File.Exists(own));
        Assert.False(File.Exists(deleted));
    }

    private bool TryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, Path.Combine(_root, target));
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return false; // Windows allows links only to administrators and in developer mode.
        }
    }

    /// <summary>This account stands in for the user who is signed in while KASPAR runs as another one.</summary>
    [SystemFact]
    public void Another_user_is_cleaned_in_their_own_folders()
    {
        using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
        var sid = self.User!.Value;
        var profile = SignedInUser.ProfileFolder(sid)!;
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), profile, ignoreCase: true);

        var name = "kaspar-" + Guid.NewGuid().ToString("N");
        var temp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp", name);
        var bin = Path.Combine(Path.GetPathRoot(profile)!, "$Recycle.Bin", sid);
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(bin);
        var deleted = Path.Combine(bin, "$R" + name);
        try
        {
            File.WriteAllBytes(Path.Combine(temp, "a.tmp"), new byte[100]);
            CleanupFolder[] folders = [new(profile, Path.Combine("AppData", "Local", "Temp", name))];
            Assert.Equal(new CleanupResult(100, 0), DiskCleanup.Clean(folders, DateTime.UtcNow.AddMinutes(1)));

            File.WriteAllBytes(deleted, new byte[100]);
            var areas = DiskCleanup.Areas((sid, profile));
            Assert.Equal(DiskCleanup.Areas().Select(a => a.Name), areas.Select(a => a.Name));
            var area = areas.Single(a => a.Name == "Recycle Bin");
            Assert.True(area.Measure(CancellationToken.None) >= 100);
            Assert.True(area.Clean().Bytes >= 100);
            Assert.False(File.Exists(deleted));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
            File.Delete(deleted);
        }
    }

    [SystemFact]
    public void Real_areas_can_be_measured()
    {
        Assert.All(DiskCleanup.Areas(), area => Assert.True(area.Measure(CancellationToken.None) >= 0, area.Name));
    }
}
