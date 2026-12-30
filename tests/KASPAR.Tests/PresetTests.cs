using KASPAR.Models;
using KASPAR.Services;
using Xunit;

namespace KASPAR.Tests;

public sealed class PresetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A renamed or mistyped id would silently drop out of the preset.</summary>
    [Fact]
    public void Presets_contain_only_known_tweaks_that_can_be_reverted()
    {
        var scripts = ScriptCatalog.Categories.SelectMany(c => c.Scripts).ToList();
        Assert.All(TweakPreset.All, preset =>
        {
            var plan = preset.ToProfile().Plan(scripts, new FakeRegistry(), 26100);
            Assert.Empty(plan.Unsupported);
            Assert.Empty(plan.NeedNewerWindows);
            Assert.Equal(preset.Tweaks.Order(), plan.ToTurnOn.Select(t => t.Script.Id).Order());
            Assert.All(plan.ToTurnOn, t => Assert.NotNull(t.Script.Revert));
        });
    }

    /// <summary>The name is shown to the user, and a build without one would read "Windows build 12345".</summary>
    [Fact]
    public void Required_Windows_versions_have_a_name()
    {
        var newer = ScriptCatalog.Categories.SelectMany(c => c.Scripts).Where(s => s.MinBuild > 0).ToList();
        Assert.NotEmpty(newer);
        Assert.All(newer, s => Assert.DoesNotContain("build", s.RequiredWindows));
        Assert.All(newer, s => Assert.False(s.Interactive));
    }

    [Fact]
    public void Catalog_ids_are_unique()
    {
        var ids = ScriptCatalog.Categories.SelectMany(c => c.Scripts).Select(s => s.Id).ToList();
        Assert.Equal(ids.Distinct(), ids);
    }

    [Fact]
    public void Open_categories_are_remembered_even_if_there_are_none()
    {
        var path = Path.Combine(_dir, "sub", "ui-state.json");
        var store = new UiStateStore(path);
        Assert.Null(store.LoadOpenCategories());

        store.SaveOpenCategories(["A", "B & C"]);
        Assert.Equal(["A", "B & C"], new UiStateStore(path).LoadOpenCategories());

        store.SaveOpenCategories([]);
        Assert.Equal([], new UiStateStore(path).LoadOpenCategories());

        File.WriteAllText(path, "{ broken");
        Assert.Null(store.LoadOpenCategories());
    }

    [Fact]
    public void Pinned_tweaks_and_open_categories_do_not_overwrite_each_other()
    {
        var store = new UiStateStore(Path.Combine(_dir, "ui-state.json"));
        Assert.Empty(store.LoadPinned());

        store.SaveOpenCategories(["A"]);
        store.SavePinned(["darkmode", "endtask"]);
        store.SaveOpenCategories(["B"]);

        Assert.Equal(["darkmode", "endtask"], store.LoadPinned());
        Assert.Equal(["B"], store.LoadOpenCategories());
    }

    /// <summary>The file of a version without pins.</summary>
    [Fact]
    public void An_older_file_keeps_its_open_categories()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "ui-state.json");
        File.WriteAllText(path, """{ "OpenCategories": ["A"] }""");

        Assert.Equal(["A"], new UiStateStore(path).LoadOpenCategories());
        Assert.Empty(new UiStateStore(path).LoadPinned());
    }
}
