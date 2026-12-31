using KASPAR.Models;
using KASPAR.Services;
using Xunit;

namespace KASPAR.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private string FilePath => Path.Combine(_dir, "sub", "history.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Survives_a_restart_newest_first()
    {
        var store = new HistoryStore(FilePath);
        store.Add("End Task", "Run", new ScriptResult(true, "Completed."));
        store.Add("End Task", "Revert", new ScriptResult(false, "Access denied"));

        var entries = new HistoryStore(FilePath).Entries;
        Assert.Equal(["Revert", "Run"], entries.Select(e => e.Action));
        Assert.Equal([false, true], entries.Select(e => e.Success));
        Assert.Equal("Access denied", entries[0].Message);
        Assert.InRange(DateTimeOffset.Now - entries[0].Time, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Drops_the_oldest_entries()
    {
        var store = new HistoryStore(FilePath);
        for (var i = 0; i <= HistoryStore.MaxEntries; i++)
        {
            store.Add($"{i}", "Run", new ScriptResult(true, ""));
        }
        Assert.Equal(HistoryStore.MaxEntries, store.Entries.Count);
        Assert.Equal($"{HistoryStore.MaxEntries}", store.Entries[0].Name);
        Assert.Equal("1", store.Entries[^1].Name);
    }

    [Fact]
    public void Clear_is_saved()
    {
        var store = new HistoryStore(FilePath);
        store.Add("End Task", "Run", new ScriptResult(true, ""));
        store.Clear();
        Assert.Empty(store.Entries);
        Assert.Empty(new HistoryStore(FilePath).Entries);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null, {}]")]
    public void Damaged_file_counts_as_empty(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, json);
        Assert.Empty(new HistoryStore(FilePath).Entries);
    }

    [Fact]
    public void Entries_that_cannot_be_read_are_not_replaced()
    {
        // A folder in place of the file cannot be read either.
        Directory.CreateDirectory(FilePath);
        var store = new HistoryStore(FilePath);
        store.Add("new", "Run", new ScriptResult(true, ""));
        Assert.Single(store.Entries);

        Directory.Delete(FilePath);
        File.WriteAllText(FilePath, """[{ "Time": "2026-01-01T00:00:00+00:00", "Name": "old", "Action": "Run", "Success": true, "Message": "" }]""");
        store.Add("newer", "Run", new ScriptResult(true, ""));
        Assert.Equal(["old"], new HistoryStore(FilePath).Entries.Select(e => e.Name));
    }

    [Fact]
    public void Keeps_working_when_the_file_cannot_be_written()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "sub"), "a file where the folder should be");
        var store = new HistoryStore(FilePath);
        store.Add("End Task", "Run", new ScriptResult(true, ""));
        Assert.Single(store.Entries);
    }
}
