using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;
using Xunit.Abstractions;

namespace KASPAR.Tests;

public class TweakStateTests(ITestOutputHelper output)
{
    private const RegistryHive HKCU = RegistryHive.CurrentUser;

    private static readonly RegistryTweak TwoValues = new(
        RegValue.Dword(HKCU, "K", "A", 0, 1),
        RegValue.Str(HKCU, "K", "B", "", null));

    private static TweakState State(object? a, object? b)
    {
        var registry = new FakeRegistry();
        if (a is not null) registry.Values[(HKCU, "K", "A")] = a;
        if (b is not null) registry.Values[(HKCU, "K", "B")] = b;
        return TwoValues.GetState(registry);
    }

    [Theory]
    [InlineData(0, "", TweakState.On)]
    [InlineData(null, null, TweakState.Off)]
    [InlineData(1, null, TweakState.Off)]
    [InlineData(7, "other", TweakState.Off)]
    [InlineData(0, null, TweakState.Partial)]
    [InlineData(1, "", TweakState.Partial)]
    [InlineData("0", null, TweakState.Off)] // right number, wrong registry type
    public void Compares_values(object? a, object? b, TweakState expected) => Assert.Equal(expected, State(a, b));

    [Fact]
    public void Unreadable_registry_is_unknown()
    {
        Exception[] errors = [new UnauthorizedAccessException(), new System.Security.SecurityException(), new IOException()];
        Assert.All(errors, e => Assert.Equal(TweakState.Unknown, TwoValues.GetState(new FakeRegistry { Error = e })));
    }

    [Fact]
    public void Classic_menu_needs_the_empty_default_value()
    {
        var registry = new FakeRegistry();
        Assert.Equal(TweakState.Off, TweakLibrary.ClassicRClickState(registry));
        registry.Values[(HKCU, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "")] = "";
        Assert.Equal(TweakState.On, TweakLibrary.ClassicRClickState(registry));
    }

    [Theory]
    [InlineData("506", TweakState.On)]
    [InlineData("26", TweakState.On)] // other flags changed in Settings, shortcut still off
    [InlineData("510", TweakState.Off)]
    [InlineData("junk", TweakState.Off)]
    [InlineData(null, TweakState.Off)]
    public void Sticky_keys_checks_only_the_hotkey_bit(string? flags, TweakState expected)
    {
        var registry = new FakeRegistry();
        if (flags is not null) registry.Values[(HKCU, @"Control Panel\Accessibility\StickyKeys", "Flags")] = flags;
        Assert.Equal(expected, TweakLibrary.StickyKeysHotkey.GetState(registry));
    }

    [Theory]
    [InlineData("511", "506", "507")] // Sticky Keys is switched on and must stay on
    [InlineData("26", "506", "26")]
    [InlineData("26", "510", "30")]
    [InlineData("510", "506", "506")]
    [InlineData("506", "510", "510")]
    [InlineData(null, "506", "506")]
    [InlineData("junk", "510", "510")]
    public void Sticky_keys_changes_only_the_hotkey_bit(string? current, string target, string expected) =>
        Assert.Equal(expected, TweakLibrary.MergeStickyKeysFlags(current, target));

    [Fact]
    public void Filter_hides_and_deselects_everything_that_is_not_on()
    {
        ScriptCardViewModel Card(string id, Func<IRegistryReader, TweakState>? detect) => new(new ScriptDefinition
        {
            Id = id, Name = id, Description = "", Tag = ScriptTag.Safe, Detect = detect,
        }, 26100) { IsSelected = true };

        var on = Card("on", _ => TweakState.On);
        ScriptCardViewModel[] others = [Card("off", _ => TweakState.Off), Card("partial", _ => TweakState.Partial), Card("unknown", null)];
        var category = new CategoryViewModel { Name = "C", Scripts = [on, .. others] };
        foreach (var card in category.Scripts) card.RefreshState(new FakeRegistry());

        category.ApplyFilter(onlyOn: false);
        Assert.Equal(4, category.VisibleScripts.Count);
        Assert.All(category.Scripts, c => Assert.True(c.IsSelected));

        category.ApplyFilter(onlyOn: true);
        Assert.Equal([on], category.VisibleScripts);
        Assert.True(on.IsSelected);
        Assert.All(others, c => Assert.False(c.IsSelected));

        category.ApplyFilter(onlyOn: false);
        Assert.Equal(4, category.VisibleScripts.Count);
    }

    [Fact]
    public void Only_undetectable_catalog_entries_are_unknown()
    {
        var unknown = ScriptCatalog.Categories.SelectMany(c => c.Scripts)
            .Where(s => s.GetState(new FakeRegistry()) == TweakState.Unknown).Select(s => s.Id);
        Assert.Equal(["apppermissions", "localaccount", "uninstallapps", "updateprograms", "windowsupdates", "windowsfeatures", "contextmenu", "powerplan", "sleepbattery", "startupapps", "services", "freeupspace", "spaceusage", "drives", "crashes", "devsetupregion", "shutdownnoupdate", "micvolume", "dnsservers", "fixproblems", "pcbackup", "securitycheck"], unknown);
    }

    /// <summary>Prints the state of this PC. Read-only.</summary>
    [Fact]
    [Trait("Category", "Live")]
    public void Live_report()
    {
        var reader = new SystemRegistryReader();
        foreach (var s in ScriptCatalog.Categories.SelectMany(c => c.Scripts))
        {
            output.WriteLine($"{s.GetState(reader),-8} {s.Name}");
        }
    }
}
