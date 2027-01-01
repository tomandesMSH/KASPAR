using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class SpaceUsageTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kaspar").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Create(string path, int size)
    {
        var file = Path.GetFullPath(Path.Combine(_root, path));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[size]);
        return file;
    }

    private SpaceFolder Scan() => SpaceUsage.Scan(_root, bigFile: 100);

    [Fact]
    public void Adds_up_everything_below_a_folder()
    {
        Create("top.bin", 10);
        Create("games/a.pak", 500);
        Create("games/saves/deep/b.sav", 70);
        Create("photos/c.jpg", 200);

        var top = Scan();

        Assert.Equal((780, 4), (top.Size, top.Files));
        Assert.Equal(0, top.Unreadable);
        var games = Assert.Single(top.Folders, f => f.Name == "games");
        Assert.Equal((570, 2), (games.Size, games.Files));
        Assert.Equal(Path.Combine(_root, "games", "saves"), Assert.Single(games.Folders).Path);
    }

    [Fact]
    public void Lists_the_largest_first_and_the_rest_in_one_line()
    {
        Create("small.txt", 10);
        Create("big.iso", 300);
        Create("games/a.pak", 500);
        Create("photos/c.jpg", 200);
        Directory.CreateDirectory(Path.Combine(_root, "empty"));

        var entries = SpaceUsage.Entries(Scan(), 10);
        Assert.Equal([("games", 500), ("big.iso", 300), ("photos", 200), ("Everything else", 10)], entries.Select(e => (e.Name, e.Size)));
        Assert.Equal([true, false, true, false], entries.Select(e => e.Folder is not null));
        Assert.Equal(Path.Combine(_root, "big.iso"), entries[1].Path);
        Assert.Null(entries[3].Path);

        Assert.Equal([("games", 500), ("Everything else", 510)], SpaceUsage.Entries(Scan(), 1).Select(e => (e.Name, e.Size)));
    }

    [Fact]
    public void A_folder_with_only_small_files_says_so()
    {
        Create("a.txt", 10);
        Create("b.txt", 20);

        Assert.Equal(new SpaceEntry("Small files", 30, null), Assert.Single(SpaceUsage.Entries(Scan(), 10)));
    }

    [Fact]
    public void An_empty_folder_has_no_entries()
    {
        Assert.Empty(SpaceUsage.Entries(Scan(), 10));
        Assert.Empty(SpaceUsage.LargestFiles(Scan(), 10));
    }

    [Fact]
    public void Finds_the_largest_files_in_all_folders()
    {
        Create("a.iso", 300);
        Create("x/y/z/b.vhdx", 900);
        Create("x/c.zip", 400);
        Create("x/d.zip", 150);
        Create("x/small.txt", 99);

        Assert.Equal(
            [(Path.Combine(_root, "x", "y", "z", "b.vhdx"), 900), (Path.Combine(_root, "x", "c.zip"), 400), (Path.Combine(_root, "a.iso"), 300)],
            SpaceUsage.LargestFiles(Scan(), 3).Select(e => (e.Path!, e.Size)));
        Assert.Equal(4, SpaceUsage.LargestFiles(Scan(), 10).Count);
    }

    [Fact]
    public void Folders_nested_very_deep_are_no_problem()
    {
        var path = string.Join('/', Enumerable.Repeat("d", 1000));
        Create($"{path}/a.bin", 5);

        Assert.Equal((5, 1), (Scan().Size, Scan().Files));
    }

    [Fact]
    public void Stops_when_it_is_told_to() =>
        Assert.ThrowsAny<OperationCanceledException>(() => SpaceUsage.Scan(_root, stop: new CancellationToken(canceled: true)));

    [Fact]
    public void A_drive_that_is_gone_is_an_error_and_not_an_empty_drive() =>
        Assert.ThrowsAny<IOException>(() => SpaceUsage.Scan(Path.Combine(_root, "missing")));

    [Theory]
    [InlineData(@"C:\hiberfil.sys", "powercfg")]
    [InlineData(@"C:\Windows.old", "previous Windows")]
    [InlineData(@"c:\WINDOWS\WinSxS", "Do not delete")]
    [InlineData(@"D:\$RECYCLE.BIN", "Files you deleted")]
    [InlineData(@"C:\Users\Anna\AppData", "Settings and data")]
    [InlineData(@"C:\Users\Anna\AppData\Local\Docker\disk.vhdx", "virtual drive")]
    public void Explains_well_known_files_and_folders(string path, string expected) =>
        Assert.Contains(expected, SpaceUsage.Explain(path));

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\Anna")]
    [InlineData(@"C:\Users\Anna\Windows")] // only the one right below the drive is the real one
    [InlineData(@"D:\Backup\hiberfil.sys")]
    [InlineData(@"C:\Users\Anna\Videos\film.mkv")]
    public void Says_nothing_about_the_files_of_the_user(string path) => Assert.Null(SpaceUsage.Explain(path));
}
