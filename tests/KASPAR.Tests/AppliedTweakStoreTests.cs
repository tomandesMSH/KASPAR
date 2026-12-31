using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class AppliedTweakStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private string FilePath => Path.Combine(_dir, "sub", "applied.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static ScriptDefinition Script(string id, TweakState state) => new()
    {
        Id = id, Name = id, Description = "", Tag = ScriptTag.Safe, Detect = _ => state,
    };

    private static string[] Reverted(AppliedTweakStore store, params ScriptDefinition[] scripts) =>
        store.FindReverted(scripts, new FakeRegistry()).Select(r => $"{r.Script.Id}@{r.AppliedOnBuild}").ToArray();

    [Fact]
    public void Reports_only_remembered_tweaks_that_are_off_or_partial()
    {
        new AppliedTweakStore(FilePath).Add(["on", "off", "partial", "unknown", "gone-from-catalog"], "1.2");

        var reloaded = new AppliedTweakStore(FilePath);
        Assert.Equal(["off@1.2", "partial@1.2"], Reverted(reloaded,
            Script("on", TweakState.On), Script("off", TweakState.Off), Script("partial", TweakState.Partial),
            Script("unknown", TweakState.Unknown), Script("never-applied", TweakState.Off),
            Script("never-applied-partial", TweakState.Partial)));
    }

    [Fact]
    public void Reapplying_updates_the_build_and_removing_forgets()
    {
        var store = new AppliedTweakStore(FilePath);
        store.Add(["a", "b"], "1");
        store.Add(["a"], "2");
        store.Remove(["b"]);
        Assert.Equal(["a@2"], Reverted(new AppliedTweakStore(FilePath), Script("a", TweakState.Off), Script("b", TweakState.Off)));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData("null")]
    [InlineData("[]")]
    public void Damaged_file_is_treated_as_empty(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);
        var store = new AppliedTweakStore(FilePath);
        Assert.Empty(Reverted(store, Script("a", TweakState.Off)));
        store.Add(["a"], "1");
        Assert.Single(Reverted(new AppliedTweakStore(FilePath), Script("a", TweakState.Off)));
    }

    [Fact]
    public void Finds_what_can_be_undone()
    {
        RegistryTweak Values(string name) => new(RegValue.Dword(RegistryHive.CurrentUser, "Key", name, 1, null));
        var registry = new FakeRegistry();
        var originals = new OriginalValueStore(Path.Combine(_dir, "originals.json"));
        var failedRevert = Values("failed");
        failedRevert.Apply(registry, originals);
        ScriptDefinition Undoable(string id, TweakState state, RegistryTweak? values = null, Func<OriginalValueStore, bool>? saved = null) => new()
        {
            Id = id, Name = id, Description = "", Tag = ScriptTag.Safe, Detect = saved is null ? _ => state : null,
            Revert = () => { }, RegistryValues = values, HasSavedChange = saved,
        };
        var store = new AppliedTweakStore(FilePath);
        store.Add(["on", "partial", "off", "no-revert"], "1");

        var found = store.FindToUndo(
        [
            Undoable("on", TweakState.On), Undoable("partial", TweakState.Partial), Undoable("off", TweakState.Off),
            Script("no-revert", TweakState.On), Undoable("own", TweakState.On, Values("own")),
            Undoable("failed-revert", TweakState.On, failedRevert),
            Undoable("mic", TweakState.Unknown, saved: _ => true), Undoable("mic-untouched", TweakState.Unknown, saved: _ => false),
        ], registry, originals);

        Assert.Equal(["on", "partial", "failed-revert", "mic"], found.Select(s => s.Id));
    }

    [Fact]
    public void Every_tweak_that_can_be_reverted_can_be_found_again() =>
        Assert.All(ScriptCatalog.Categories.SelectMany(c => c.Scripts).Where(s => s.Revert is not null),
            s => Assert.True(s.Detect is not null || s.HasSavedChange is not null, s.Id));

    /// <summary>A folder in place of the file cannot be read either, on every system and for every user.</summary>
    [Fact]
    public void A_list_that_cannot_be_read_is_not_replaced()
    {
        Directory.CreateDirectory(FilePath);
        var store = new AppliedTweakStore(FilePath);
        Assert.Throws<IOException>(() => store.Add(["new"], "2"));
        Assert.Throws<IOException>(() => Reverted(store, Script("new", TweakState.Off)));

        Directory.Delete(FilePath);
        File.WriteAllText(FilePath, """{ "old": "1" }""");
        store.Add(["new"], "2");
        Assert.Equal(["old@1", "new@2"], Reverted(new AppliedTweakStore(FilePath), Script("old", TweakState.Off), Script("new", TweakState.Off)));
    }

    [Fact]
    public void Build_includes_the_update_revision()
    {
        var registry = new FakeRegistry();
        Assert.DoesNotContain('.', WindowsBuild.Current(registry));
        registry.Values[(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR")] = 4061;
        Assert.EndsWith(".4061", WindowsBuild.Current(registry));
    }
}
