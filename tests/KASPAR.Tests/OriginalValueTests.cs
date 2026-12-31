using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class OriginalValueTests : IDisposable
{
    private const RegistryHive HKCU = RegistryHive.CurrentUser;
    private const RegistryHive HKLM = RegistryHive.LocalMachine;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();
    private string FilePath => Path.Combine(_dir, "sub", "original.json");

    /// <summary>A new instance each time, like after a restart of the app.</summary>
    private OriginalValueStore Store() => new(FilePath);

    private static readonly RegistryTweak Tweak = new(
        RegValue.Dword(HKCU, "K", "WithDefault", 0, 1),
        RegValue.Dword(HKLM, "K", "Policy", 0, null),
        RegValue.Str(HKCU, "K", "Text", "", null));

    private object? this[RegistryHive hive, string name]
    {
        get => _registry.Values.GetValueOrDefault((hive, "K", name));
        set => _registry.Values[(hive, "K", name)] = value!;
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Revert_puts_the_users_own_values_back()
    {
        this[HKCU, "WithDefault"] = 7;
        this[HKLM, "Policy"] = 1;
        this[HKCU, "Text"] = "mine";

        Tweak.Apply(_registry, Store());
        Assert.Equal(TweakState.On, Tweak.GetState(_registry));

        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
        Assert.Equal(1, this[HKLM, "Policy"]);
        Assert.Equal("mine", this[HKCU, "Text"]);
    }

    [Fact]
    public void Revert_deletes_values_that_did_not_exist()
    {
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Empty(_registry.Values);
    }

    [Fact]
    public void Applying_twice_keeps_the_first_original()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void Applying_again_after_a_change_remembers_the_newer_value()
    {
        this[HKLM, "Policy"] = 1;
        Tweak.Apply(_registry, Store());
        this[HKLM, "Policy"] = 3;
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(3, this[HKLM, "Policy"]);
    }

    [Fact]
    public void Revert_goes_back_to_a_tweak_that_was_half_on()
    {
        this[HKCU, "WithDefault"] = 0; // set by the user, for example only the apps are dark
        this[HKLM, "Policy"] = 2;
        Assert.Equal(TweakState.Partial, Tweak.GetState(_registry));

        Tweak.Apply(_registry, Store());
        Tweak.Apply(_registry, Store());
        Assert.Equal(["0", "2", "not set"], Tweak.Describe(_registry, Store()).Select(c => c.AfterRevert));

        Tweak.Revert(_registry, Store());
        Assert.Equal(0, this[HKCU, "WithDefault"]);
        Assert.Equal(2, this[HKLM, "Policy"]);
        Assert.Null(this[HKCU, "Text"]);

        // Nothing is remembered any more, so what is still on goes to the Windows default. The rest is not from the tweak.
        Tweak.Revert(_registry, Store());
        Assert.Equal(1, this[HKCU, "WithDefault"]);
        Assert.Equal(2, this[HKLM, "Policy"]);
        Assert.Equal(TweakState.Off, Tweak.GetState(_registry));
    }

    [Fact]
    public void Applying_again_after_windows_reverted_a_part_keeps_the_first_originals()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        _registry.Values.Remove((HKLM, "K", "Policy"));
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
        Assert.Equal(TweakState.Off, Tweak.GetState(_registry));
    }

    [Fact]
    public void Preview_of_a_half_on_tweak_says_what_revert_will_do()
    {
        this[HKCU, "WithDefault"] = 0;
        var before = Tweak.Describe(_registry, Store()).Select(c => c.AfterRevert).ToList();
        Assert.Equal(["0", "not set", "not set"], before);
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(before, Tweak.Describe(_registry, Store()).Select(c => c.Now));
    }

    [Theory]
    [InlineData(null)] // applied by a version that did not save anything
    [InlineData("{ broken")]
    [InlineData("null")]
    [InlineData("""{ "CurrentUser\\K\\WithDefault": null }""")]
    public void Without_a_saved_value_the_default_is_used(string? file)
    {
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, file);
        }
        this[HKCU, "WithDefault"] = 0;
        this[HKLM, "Policy"] = 0;

        Tweak.Revert(_registry, Store());
        Assert.Equal(1, this[HKCU, "WithDefault"]);
        Assert.Null(this[HKLM, "Policy"]);
    }

    [Fact]
    public void Revert_of_a_tweak_that_was_never_on_keeps_the_users_values()
    {
        this[HKCU, "WithDefault"] = 7;
        this[HKLM, "Policy"] = 2;
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
        Assert.Equal(2, this[HKLM, "Policy"]);
        Assert.Equal(2, _registry.Values.Count);
    }

    [Fact]
    public void Reverting_twice_keeps_the_users_values()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void Reverting_forgets_the_saved_values()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        this[HKCU, "WithDefault"] = 0; // turned on again, but not by KASPAR
        Tweak.Revert(_registry, Store());
        Assert.Equal(1, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void Data_of_another_type_is_not_saved()
    {
        this[HKCU, "WithDefault"] = new byte[] { 1 };
        Tweak.Apply(_registry, Store());
        Tweak.Revert(_registry, Store());
        Assert.Equal(1, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void Nothing_changes_when_the_originals_cannot_be_saved()
    {
        File.WriteAllText(_dir, ""); // a file where the folder should be
        try
        {
            this[HKCU, "WithDefault"] = 7;
            Assert.Throws<IOException>(() => Tweak.Apply(_registry, Store()));
            Assert.Equal(7, this[HKCU, "WithDefault"]);
            Assert.Single(_registry.Values);
        }
        finally
        {
            File.Delete(_dir);
        }
    }

    [Fact]
    public void A_tweak_that_fails_halfway_leaves_nothing_behind()
    {
        this[HKCU, "WithDefault"] = 7;
        _registry.Refuses = (name, _) => name == "Text"; // the last of three
        Assert.Throws<UnauthorizedAccessException>(() => Tweak.Apply(_registry, Store()));

        Assert.Equal(7, this[HKCU, "WithDefault"]);
        Assert.Single(_registry.Values);
        Assert.Empty(Store().Ids(""));
    }

    [Fact]
    public void A_failed_second_run_keeps_the_first_originals()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        this[HKCU, "WithDefault"] = 5;
        this[HKCU, "Text"] = "changed";
        _registry.Refuses = (name, _) => name == "Text";
        Assert.Throws<UnauthorizedAccessException>(() => Tweak.Apply(_registry, Store()));
        Assert.Equal(5, this[HKCU, "WithDefault"]);
        Assert.Equal(7, Store().Find(@"CurrentUser\K\WithDefault")?.Number);
    }

    [Fact]
    public void Originals_stay_saved_when_a_failed_tweak_cannot_be_put_back()
    {
        this[HKCU, "WithDefault"] = 7;
        _registry.Refuses = (name, value) => name == "Text" || value is 7;
        Assert.Throws<UnauthorizedAccessException>(() => Tweak.Apply(_registry, Store()));

        _registry.Refuses = (_, _) => false;
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_not_taken_for_empty()
    {
        this[HKCU, "WithDefault"] = 7;
        Tweak.Apply(_registry, Store());
        var other = new RegistryTweak(RegValue.Dword(HKCU, "K", "Other", 1, null));
        var store = Store();
        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => other.Apply(_registry, store));
            Assert.Throws<IOException>(() => Tweak.Revert(_registry, store));
            Assert.Null(this[HKCU, "Other"]);
            Assert.Equal(0, this[HKCU, "WithDefault"]);
        }

        other.Apply(_registry, store);
        Tweak.Revert(_registry, Store());
        Assert.Equal(7, this[HKCU, "WithDefault"]);
    }

    [Fact]
    public void A_damaged_file_is_kept_as_a_copy()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{ broken");
        Tweak.Apply(_registry, Store());
        Assert.Equal("{ broken", File.ReadAllText(FilePath + ".damaged"));
        Assert.NotEmpty(Store().Ids(""));
    }

    [Fact]
    public void Sticky_keys_keeps_flags_changed_while_the_tweak_was_on()
    {
        var flags = (HKCU, @"Control Panel\Accessibility\StickyKeys", "Flags");
        _registry.Values[flags] = "510";
        TweakLibrary.StickyKeysHotkey.Apply(_registry, Store());
        Assert.Equal("506", _registry.Values[flags]);
        _registry.Values[flags] = "507"; // Sticky Keys switched on in Settings
        TweakLibrary.StickyKeysHotkey.Revert(_registry, Store());
        Assert.Equal("511", _registry.Values[flags]);
    }

    private sealed class FakeMicrophone(string id) : IMicrophone
    {
        public string Id => id;
        public float Level { get; set; }
        public bool Muted { get; set; }
    }

    private sealed class FakeMicrophones(params FakeMicrophone[] connected) : IMicrophones
    {
        /// <summary>All connected ones unless a test says otherwise.</summary>
        public IReadOnlyList<IMicrophone> Default { get; set; } = connected;
        public IReadOnlyList<IMicrophone> Defaults() => Default;
        public IMicrophone? Find(string id) => connected.FirstOrDefault(m => m.Id == id);
    }

    [Theory]
    [InlineData(0.42f, false)]
    [InlineData(0.42f, true)]
    [InlineData(1f, true)]
    [InlineData(1f, false)]
    [InlineData(0f, false)]
    public void Microphone_gets_its_earlier_volume_back(float level, bool muted)
    {
        var mic = new FakeMicrophone("a") { Level = level, Muted = muted };
        var mics = new FakeMicrophones(mic);
        MicrophoneVolume.Apply(mics, Store());
        MicrophoneVolume.Apply(mics, Store());
        Assert.Equal((1f, false), (mic.Level, mic.Muted));

        MicrophoneVolume.Revert(mics, Store());
        Assert.Equal((level, muted), (mic.Level, mic.Muted));
    }

    [Fact]
    public void Microphone_for_calls_is_changed_and_put_back_too()
    {
        var desk = new FakeMicrophone("{0.0.1}.{desk}") { Level = 0.3f };
        var headset = new FakeMicrophone("{0.0.1}.{headset}") { Level = 0.6f, Muted = true };
        var mics = new FakeMicrophones(desk, headset);
        MicrophoneVolume.Apply(mics, Store());
        Assert.Equal((1f, 1f, false), (desk.Level, headset.Level, headset.Muted));

        MicrophoneVolume.Revert(mics, Store());
        Assert.Equal((0.3f, 0.6f, true), (desk.Level, headset.Level, headset.Muted));
    }

    [Fact]
    public void Revert_leaves_a_microphone_alone_that_became_the_default_later()
    {
        var old = new FakeMicrophone("old") { Level = 0.3f };
        var current = new FakeMicrophone("new") { Level = 0.8f };
        var mics = new FakeMicrophones(old, current) { Default = [old] };
        MicrophoneVolume.Apply(mics, Store());

        mics.Default = [current];
        MicrophoneVolume.Revert(mics, Store());
        Assert.Equal((0.3f, 0.8f), (old.Level, current.Level));
    }

    [Fact]
    public void Volume_of_an_unplugged_microphone_stays_saved_for_the_next_revert()
    {
        var desk = new FakeMicrophone("desk") { Level = 0.3f };
        var headset = new FakeMicrophone("headset") { Level = 0.6f };
        MicrophoneVolume.Apply(new FakeMicrophones(headset, desk), Store());

        var error = Assert.Throws<InvalidOperationException>(() => MicrophoneVolume.Revert(new FakeMicrophones(desk), Store()));
        Assert.Contains("not connected", error.Message);
        Assert.Equal((0.3f, 1f), (desk.Level, headset.Level));

        desk.Level = 0.5f; // changed by the user in the meantime
        MicrophoneVolume.Revert(new FakeMicrophones(desk, headset), Store());
        Assert.Equal((0.5f, 0.6f), (desk.Level, headset.Level));
    }

    [Fact]
    public void Microphone_without_a_saved_volume_is_left_alone()
    {
        var mic = new FakeMicrophone("a") { Level = 0.8f, Muted = true };
        var error = Assert.Throws<InvalidOperationException>(() => MicrophoneVolume.Revert(new FakeMicrophones(mic), Store()));
        Assert.Contains("no earlier volume", error.Message);
        Assert.Equal((0.8f, true), (mic.Level, mic.Muted));
    }

    [Fact]
    public void Microphone_with_a_damaged_saved_volume_is_left_alone()
    {
        var mic = new FakeMicrophone("a") { Level = 0.8f, Muted = true };
        Store().Save(new Dictionary<string, SavedValue?> { [@"Microphone\a\Level"] = new(null, "loud") });
        MicrophoneVolume.Revert(new FakeMicrophones(mic), Store());
        Assert.Equal((0.8f, true), (mic.Level, mic.Muted));
        Assert.Empty(Store().Ids(""));
    }
}
