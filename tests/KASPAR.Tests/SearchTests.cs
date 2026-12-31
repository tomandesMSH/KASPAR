using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class SearchTests
{
    private static List<CategoryViewModel> Catalog() => ScriptCatalog.Categories
        .Select(c => new CategoryViewModel { Name = c.Name, Scripts = c.Scripts.Select(s => new ScriptCardViewModel(s, 26100)).ToList() })
        .ToList();

    [Theory]
    [InlineData("ask copilot", "askcopilotdisable")]
    [InlineData("  MENU   start ", "startads")] // any order, any case
    [InlineData("end task", "endtask")]
    [InlineData("AllowTelemetry", "disableadid")] // name of a registry value
    [InlineData("shell sticky", "stickykeys")] // category and name
    [InlineData("nothing like this", null)]
    public void Finds_tweaks(string search, string? expected)
    {
        var categories = Catalog();
        foreach (var category in categories) category.ApplyFilter(onlyOn: false, search);

        Assert.Equal(expected is null ? [] : [expected],
            categories.SelectMany(c => c.VisibleScripts).Select(s => s.Definition.Id));
    }

    [Fact]
    public void Search_keeps_the_selection_and_an_empty_search_shows_everything()
    {
        var category = Catalog()[0];
        category.Scripts[0].IsSelected = true;

        category.ApplyFilter(onlyOn: false, "nothing like this");
        Assert.False(category.HasVisibleScripts);
        Assert.True(category.Scripts[0].IsSelected);

        category.ApplyFilter(onlyOn: false, " ");
        Assert.Equal(category.Scripts, category.VisibleScripts);
    }

    [Theory]
    [InlineData("darkmode", "Turn on now", "Turn off now")]
    [InlineData("micvolume", "Run now", "Run now")] // never on or off
    [InlineData("startupapps", "Open", "Open")]
    public void Right_click_menu_offers_the_opposite_of_the_state(string id, string before, string afterApply)
    {
        var card = Catalog().SelectMany(c => c.Scripts).Single(s => s.Definition.Id == id);
        var registry = new FakeRegistry();
        card.RefreshState(registry);
        Assert.Equal(before, card.QuickActionLabel);

        registry.Values[(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme")] = 0;
        registry.Values[(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme")] = 0;
        card.RefreshState(registry);
        Assert.Equal(afterApply, card.QuickActionLabel);
    }

    [Fact]
    public void A_tweak_for_a_newer_Windows_is_not_offered_but_can_be_turned_off()
    {
        var state = TweakState.Off;
        var card = new ScriptCardViewModel(new ScriptDefinition
        {
            Id = "a", Name = "a", Description = "", Tag = ScriptTag.Safe, Detect = _ => state, Revert = () => { },
            MinBuild = KASPAR.Services.WindowsBuild.Windows11,
        }, 19045);
        var category = new CategoryViewModel { Name = "C", Scripts = [card] };

        category.RefreshStates(new FakeRegistry());
        Assert.False(card.IsUsable);
        Assert.Equal("N/A", card.StateLabel);
        Assert.Equal("Needs Windows 11", card.QuickActionLabel);
        Assert.Equal("0 of 0 on", category.OnSummary);

        var changed = new List<string?>();
        card.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        state = TweakState.On; // an earlier KASPAR ran it anyway
        category.RefreshStates(new FakeRegistry());
        Assert.True(card.IsUsable);
        Assert.Contains(nameof(card.IsUsable), changed);
        Assert.Equal("On", card.StateLabel);
        Assert.Contains("does nothing before Windows 11", card.StateHint);
        Assert.Equal("Turn off now", card.QuickActionLabel);
        Assert.Equal("1 of 1 on", category.OnSummary);
    }

    [Fact]
    public void Summary_counts_only_tweaks_that_can_be_on()
    {
        ScriptCardViewModel Card(string id, Func<IRegistryReader, TweakState>? detect) => new(new ScriptDefinition
        {
            Id = id, Name = id, Description = "", Tag = ScriptTag.Safe, Detect = detect,
        }, 26100);
        var category = new CategoryViewModel
        {
            Name = "C",
            Scripts = [Card("a", _ => TweakState.On), Card("b", _ => TweakState.Partial), Card("tool", null)],
        };
        var changed = new List<string?>();
        category.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        category.RefreshStates(new FakeRegistry());

        Assert.Equal("1 of 2 on", category.OnSummary);
        Assert.Contains(nameof(category.OnSummary), changed);
        Assert.Equal("1/2", category.ShortOnSummary);
        Assert.Contains(nameof(category.ShortOnSummary), changed);
    }

    /// <summary>Run would open every tool one after another, and a single card without Revert turns that button off.</summary>
    [Fact]
    public void Select_all_takes_every_tweak_that_can_be_reverted_and_no_tool()
    {
        var cards = ScriptCatalog.Categories.SelectMany(c => c.Scripts).Select(s => new ScriptCardViewModel(s, 26100)).ToList();
        var selected = cards.Where(c => c.IsInSelectAll).ToList();
        Assert.DoesNotContain(selected, c => c.IsTool);
        Assert.All(selected, c => Assert.NotNull(c.Definition.Revert));
        Assert.Equal(cards.Count(c => !c.IsTool), selected.Count);
    }
}
