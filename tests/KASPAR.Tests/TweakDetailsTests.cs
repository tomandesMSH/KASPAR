using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class TweakDetailsTests : IDisposable
{
    private const RegistryHive HKCU = RegistryHive.CurrentUser;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();
    private readonly OriginalValueStore _originals;

    public TweakDetailsTests() => _originals = new(Path.Combine(_dir, "original.json"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static readonly RegistryTweak Tweak = new(RegValue.Dword(HKCU, @"Soft\K", "A", 0, 1));

    [Fact]
    public void Shows_the_value_now_when_on_and_after_revert()
    {
        _registry.Values[(HKCU, @"Soft\K", "A")] = 7;
        Assert.Equal([new RegistryChange(@"HKEY_CURRENT_USER\Soft\K", "A", "7", "0", "7")], Tweak.Describe(_registry, _originals));

        Tweak.Apply(_registry, _originals);
        Assert.Equal([new RegistryChange(@"HKEY_CURRENT_USER\Soft\K", "A", "0", "0", "7")], Tweak.Describe(_registry, _originals));
    }

    [Fact]
    public void Uses_the_windows_default_when_the_earlier_value_is_not_known()
    {
        _registry.Values[(HKCU, @"Soft\K", "A")] = 0;
        Assert.Equal("1", Tweak.Describe(_registry, _originals)[0].AfterRevert);
    }

    [Fact]
    public void Unreadable_values_are_reported()
    {
        var change = Tweak.Describe(new FakeRegistry { Error = new UnauthorizedAccessException() }, _originals)[0];
        Assert.Equal(("cannot be read", "0", "unknown"), (change.Now, change.WhenOn, change.AfterRevert));
    }

    [Fact]
    public void Sticky_keys_keeps_the_other_flags()
    {
        _registry.Values[(HKCU, @"Control Panel\Accessibility\StickyKeys", "Flags")] = "511";
        var change = TweakLibrary.StickyKeysHotkey.Describe(_registry, _originals)[0];
        Assert.Equal(("\"511\"", "\"507\"", "\"511\""), (change.Now, change.WhenOn, change.AfterRevert));
    }

    /// <summary>The prediction must be what Apply and Revert really leave behind, for every tweak of the catalog.</summary>
    [Fact]
    public void Prediction_matches_what_the_tweaks_do()
    {
        var tweaks = ScriptCatalog.Categories.SelectMany(c => c.Scripts)
            .Where(s => s.RegistryValues is not null).Select(s => s.RegistryValues!).ToList();
        Assert.Equal(47, tweaks.Count);
        foreach (var tweak in tweaks)
        {
            var before = tweak.Describe(_registry, _originals);
            tweak.Apply(_registry, _originals);
            Assert.Equal(before.Select(c => c.WhenOn), tweak.Describe(_registry, _originals).Select(c => c.Now));
            var on = tweak.Describe(_registry, _originals);
            tweak.Revert(_registry, _originals);
            var after = tweak.Describe(_registry, _originals).Select(c => c.Now).ToList();
            Assert.Equal(on.Select(c => c.AfterRevert), after);
            Assert.Equal(before.Select(c => c.AfterRevert), after);
        }
    }

    [Fact]
    public void Every_tweak_with_a_state_shows_its_values() =>
        Assert.All(ScriptCatalog.Categories.SelectMany(c => c.Scripts),
            s => Assert.Equal(s.Detect is not null, s.RegistryValues is not null));
}
