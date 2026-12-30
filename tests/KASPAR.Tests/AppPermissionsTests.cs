using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class AppPermissionsTests
{
    private const string Webcam = AppPermissions.ConsentStore + @"\webcam";
    private static readonly DateTimeOffset Noon = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeRegistry _registry = new();

    private AppPermission Camera(int build = 26100) =>
        AppPermissions.List(_registry, family => family.StartsWith("Gone") ? null : ("Name of " + family, ""), build)[0];

    private void Set(string key, string value) => _registry.WriteValue(RegistryHive.CurrentUser, key, "Value", value);

    private void Used(string key, long start, long stop)
    {
        _registry.WriteValue(RegistryHive.CurrentUser, key, "LastUsedTimeStart", start);
        _registry.WriteValue(RegistryHive.CurrentUser, key, "LastUsedTimeStop", stop);
    }

    [Fact]
    public void Everything_is_allowed_on_a_PC_without_any_values()
    {
        var permissions = AppPermissions.List(_registry, _ => null, 26100);

        Assert.Equal(["Camera", "Microphone", "Location"], permissions.Select(p => p.Name));
        Assert.All(permissions, p =>
        {
            Assert.Equal(PermissionLock.None, p.Lock);
            Assert.True(p.AllApps.Allowed);
            Assert.True(p.DesktopPrograms!.Allowed);
            Assert.Empty(p.Apps);
            Assert.Empty(p.Programs);
        });
    }

    [Fact]
    public void Lists_installed_apps_by_name_with_their_last_use()
    {
        Set(Webcam + @"\Zed_1", "Allow");
        Used(Webcam + @"\Zed_1", Noon.ToFileTime(), Noon.AddMinutes(5).ToFileTime());
        Set(Webcam + @"\Asks_1", "Prompt");
        Set(Webcam + @"\Denied_1", "Deny");
        Set(Webcam + @"\Gone_1", "Allow");
        Set(Webcam + @"\NonPackaged", "Deny");

        var camera = Camera();

        Assert.Equal(
            [("Name of Asks_1", false, null), ("Name of Denied_1", false, null), ("Name of Zed_1", true, Noon.AddMinutes(5))],
            camera.Apps.Select(a => (a.Name, a.Allowed, a.LastUsed?.Time)));
        Assert.True(camera.AllApps.Allowed);
        Assert.False(camera.DesktopPrograms!.Allowed);
    }

    [Fact]
    public void Lists_desktop_programs_with_the_latest_first_and_those_using_it_now_on_top()
    {
        Used(Webcam + @"\NonPackaged\C:#Apps#Old.exe", Noon.AddDays(-9).ToFileTime(), Noon.AddDays(-9).ToFileTime());
        Used(Webcam + @"\NonPackaged\C:#Apps#New.exe", Noon.ToFileTime(), Noon.ToFileTime());
        Used(Webcam + @"\NonPackaged\C:#Apps#Now.exe", Noon.AddDays(-1).ToFileTime(), 0);
        Used(Webcam + @"\NonPackaged\C:#Apps#Never.exe", 0, 0);
        Used(Webcam + @"\NonPackaged\C:#Apps#Damaged.exe", long.MaxValue, 0);

        var programs = Camera().Programs;

        Assert.Equal(["Now", "New", "Old"], programs.Select(p => p.Name));
        Assert.Equal(@"C:\Apps\Now.exe", programs[0].Path);
        Assert.Null(programs[0].LastUsed.Stopped);
    }

    [Fact]
    public void Changes_only_the_switch_that_was_chosen()
    {
        Set(Webcam, "Allow");
        Set(Webcam + @"\Chat_1", "Allow");
        Set(Webcam + @"\Other_1", "Allow");

        AppPermissions.SetAllowed(_registry, Camera().Apps[0], allowed: false);
        Assert.Equal([false, true], Camera().Apps.Select(a => a.Allowed));
        AppPermissions.SetAllowed(_registry, Camera().Apps[0], allowed: true);
        Assert.Equal([true, true], Camera().Apps.Select(a => a.Allowed));

        AppPermissions.SetAllowed(_registry, Camera().DesktopPrograms!, allowed: false);
        Assert.Equal("Deny", _registry.ReadValue(RegistryHive.CurrentUser, Webcam + @"\NonPackaged", "Value"));
        Assert.True(Camera().AllApps.Allowed);

        AppPermissions.SetAllowed(_registry, Camera().AllApps, allowed: false);
        Assert.Equal("Deny", _registry.ReadValue(RegistryHive.CurrentUser, Webcam, "Value"));
        Assert.Equal([true, true], Camera().Apps.Select(a => a.Allowed));
    }

    [Theory]
    [InlineData(0, PermissionLock.None)]
    [InlineData(1, PermissionLock.Policy)]
    [InlineData(2, PermissionLock.Policy)]
    public void Tells_when_a_policy_decides(int policy, object expected)
    {
        _registry.WriteValue(RegistryHive.LocalMachine, AppPermissions.PolicyPath, "LetAppsAccessCamera", policy);

        Assert.Equal(expected, Camera().Lock);
    }

    [Fact]
    public void Tells_when_the_permission_is_off_for_the_whole_PC()
    {
        _registry.WriteValue(RegistryHive.LocalMachine, Webcam, "Value", "Deny");

        Assert.Equal(PermissionLock.OffForPc, Camera().Lock);
    }

    [Fact]
    public void An_app_that_cannot_be_read_does_not_hide_the_others()
    {
        Set(Webcam + @"\Chat_1", "Allow");
        Set(Webcam + @"\Locked_1", "Allow");
        _registry.Hides = path => path.Contains("Locked_1");

        Assert.Equal("Name of Chat_1", Assert.Single(Camera().Apps).Name);
    }

    [Fact]
    public void Offers_the_switch_for_desktop_programs_only_where_Windows_has_it() => Assert.Null(Camera(17763).DesktopPrograms);
}
