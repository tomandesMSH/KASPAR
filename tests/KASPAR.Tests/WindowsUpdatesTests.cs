using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class WindowsUpdatesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 1, 30, 0, TimeSpan.FromHours(2));
    private static readonly WindowsVersion Win24H2 = new("Windows 11", "24H2");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();

    /// <summary>A new instance each time, like after a restart of the app.</summary>
    private OriginalValueStore Store() => new(Path.Combine(_dir, "original.json"));

    private static (RegistryHive, string, string) Setting(string name) => (RegistryHive.LocalMachine, WindowsUpdates.SettingsPath, name);
    private static (RegistryHive, string, string) Policy(string name) => (RegistryHive.LocalMachine, WindowsUpdates.PolicyPath, name);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Pause_writes_all_six_values_in_UTC_and_resume_removes_them()
    {
        _registry.Values[Setting("ActiveHoursStart")] = 8;
        WindowsUpdates.Pause(_registry, Now, Now.AddDays(7));

        foreach (var kind in new[] { "PauseFeatureUpdates", "PauseQualityUpdates", "PauseUpdates" })
        {
            Assert.Equal("2026-12-29T23:30:00Z", _registry.Values[Setting(kind + "StartTime")]);
            Assert.Equal("2027-01-05T23:30:00Z", _registry.Values[Setting(kind + (kind == "PauseUpdates" ? "ExpiryTime" : "EndTime"))]);
        }
        Assert.Equal(7, _registry.Values.Count);
        Assert.Equal(Now.AddDays(7), WindowsUpdates.PausedUntil(_registry, Now));

        WindowsUpdates.Resume(_registry);
        Assert.Null(WindowsUpdates.PausedUntil(_registry, Now));
        Assert.Equal(Setting("ActiveHoursStart"), Assert.Single(_registry.Values.Keys));
    }

    [Theory]
    [InlineData("2026-12-29T23:29:59Z")] // over
    [InlineData("")]
    [InlineData("soon")]
    [InlineData(5)]
    public void Anything_but_a_later_time_is_no_pause(object value)
    {
        _registry.Values[Setting("PauseUpdatesExpiryTime")] = value;
        Assert.Null(WindowsUpdates.PausedUntil(_registry, Now));
    }

    [Fact]
    public void A_pause_that_fails_halfway_leaves_the_earlier_one()
    {
        WindowsUpdates.Pause(_registry, Now, Now.AddDays(7));
        var before = new Dictionary<(RegistryHive, string, string), object>(_registry.Values);

        _registry.Refuses = (name, _) => name == "PauseQualityUpdatesEndTime";
        Assert.Throws<UnauthorizedAccessException>(() => WindowsUpdates.Pause(_registry, Now, Now.AddDays(35)));
        Assert.Equal(before, _registry.Values);
        Assert.Throws<UnauthorizedAccessException>(() => WindowsUpdates.Resume(_registry));
        Assert.Equal(before, _registry.Values);
    }

    [Theory]
    [InlineData(26100, "Windows 11 24H2")]
    [InlineData(19045, "Windows 10 24H2")]
    public void Names_the_installed_version(int build, string expected)
    {
        Assert.Null(WindowsUpdates.Installed(_registry, build));
        _registry.Values[(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion")] = "24H2";
        Assert.Equal(expected, WindowsUpdates.Installed(_registry, build)?.ToString());
    }

    [Fact]
    public void Version_can_be_locked_and_unlocked()
    {
        Assert.Null(WindowsUpdates.LockedRelease(_registry));
        WindowsUpdates.Lock(Win24H2, _registry, Store());
        Assert.Equal("24H2", WindowsUpdates.LockedRelease(_registry));
        Assert.Equal("Windows 11", _registry.Values[Policy("ProductVersion")]);

        WindowsUpdates.Unlock(Win24H2, _registry, Store());
        Assert.Empty(_registry.Values);
    }

    [Fact]
    public void Unlock_brings_back_a_policy_from_before_even_after_two_locks()
    {
        _registry.Values[Policy("TargetReleaseVersion")] = 1;
        _registry.Values[Policy("TargetReleaseVersionInfo")] = "22H2";
        WindowsUpdates.Lock(new("Windows 11", "23H2"), _registry, Store());
        WindowsUpdates.Lock(Win24H2, _registry, Store());
        Assert.Equal("24H2", WindowsUpdates.LockedRelease(_registry));

        WindowsUpdates.Unlock(Win24H2, _registry, Store());
        Assert.Equal("22H2", WindowsUpdates.LockedRelease(_registry));
        Assert.DoesNotContain(Policy("ProductVersion"), _registry.Values.Keys);
    }

    /// <summary>Without the policy switch the name of a release means nothing to Windows.</summary>
    [Fact]
    public void A_release_without_the_switch_is_no_lock()
    {
        _registry.Values[Policy("TargetReleaseVersionInfo")] = "24H2";
        Assert.Null(WindowsUpdates.LockedRelease(_registry));
    }
}
