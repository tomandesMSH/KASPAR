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
        var file = Path.Combine(_root, path);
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

        Assert.Equal(1500, DiskCleanup.Measure([Folder], Yesterday));
        Assert.True(File.Exists(old), "Measuring must not delete anything.");

        Assert.Equal(new CleanupResult(1500, 0), DiskCleanup.Clean([Folder], Yesterday));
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

        DiskCleanup.Clean([Folder], Yesterday);

        Assert.Equal(["fresh", "mixed"], new DirectoryInfo(Folder).GetDirectories().Select(d => d.Name).Order());
        Assert.True(File.Exists(Path.Combine(Folder, "mixed", "new.bin")));
    }

    /// <summary>The target of a link can be the user's documents.</summary>
    [Fact]
    public void Does_not_follow_links()
    {
        var document = Create("Documents/letter.txt", 10, daysOld: 3);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(Folder, "link"), Path.Combine(_root, "Documents"));
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return; // Windows allows links only to administrators and in developer mode.
        }

        Assert.Equal(0, DiskCleanup.Measure([Folder], DateTime.UtcNow.AddDays(1)));
        DiskCleanup.Clean([Folder], DateTime.UtcNow.AddDays(1));

        Assert.True(File.Exists(document));
        Assert.True(Directory.Exists(Path.Combine(Folder, "link")));
    }

    [Fact]
    public void Ignores_folders_that_are_missing_or_not_a_full_path()
    {
        string[] folders = [Path.Combine(_root, "missing"), "Temp", ""];
        Assert.Equal(0, DiskCleanup.Measure(folders, DateTime.UtcNow));
        Assert.Equal(new CleanupResult(0, 0), DiskCleanup.Clean(folders, DateTime.UtcNow));
    }

    [Fact]
    public void Stops_measuring_when_the_dialog_is_closed()
    {
        Create("Temp/old.tmp", 1, daysOld: 3);
        Assert.Throws<OperationCanceledException>(
            () => DiskCleanup.Measure([Folder], Yesterday, new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(700, "1 KB")]
    [InlineData(1_500_000, "1.4 MB")]
    [InlineData(1_020_000_000, "973 MB")]
    [InlineData(1_050_000_000, "1.0 GB")]
    [InlineData(256_000_000_000, "238 GB")]
    public void Sizes_are_short(long bytes, string expected) => Assert.Equal(expected, DiskCleanup.FormatSize(bytes));

    [SystemFact]
    public void Real_areas_can_be_measured()
    {
        Assert.All(DiskCleanup.Areas(), area => Assert.True(area.Measure(CancellationToken.None) >= 0, area.Name));
    }
}
