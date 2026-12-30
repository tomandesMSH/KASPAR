using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class StartupAppsTests : IDisposable
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string Packaged = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private IReadOnlyList<StartupApp> List() =>
        StartupApps.List(_registry, Path.Combine(_dir, "user"), Path.Combine(_dir, "common"),
            family => family.StartsWith("Gone") ? null : ("Name of " + family, family.StartsWith("Contoso") ? "Contoso" : ""));

    private void AddPackaged(string family, string task, object state) =>
        _registry.WriteValue(RegistryHive.CurrentUser, $@"{Packaged}{family}\{task}", "State", state);

    [Fact]
    public void Lists_every_source_with_the_place_where_windows_keeps_its_state()
    {
        _registry.WriteValue(RegistryHive.CurrentUser, Run, "a", "a.exe");
        _registry.WriteValue(RegistryHive.LocalMachine, Run, "b", "b.exe");
        _registry.WriteValue(RegistryHive.LocalMachine, Run32, "c", "c.exe");
        _registry.WriteValue(RegistryHive.CurrentUser, Run, "no command", " ");
        foreach (var file in new[] { "user/d.lnk", "user/desktop.ini", "common/e.lnk" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, file))!);
            File.WriteAllText(Path.Combine(_dir, file), "");
        }

        var apps = List();

        Assert.All(apps, a => Assert.True(a.Enabled));
        Assert.Equal(
            [
                ("a", RegistryHive.CurrentUser, Approved + "Run", "a"),
                ("b", RegistryHive.LocalMachine, Approved + "Run", "b"),
                ("c", RegistryHive.LocalMachine, Approved + "Run32", "c"),
                ("d", RegistryHive.CurrentUser, Approved + "StartupFolder", "d.lnk"),
                ("e", RegistryHive.LocalMachine, Approved + "StartupFolder", "e.lnk"),
            ],
            apps.Select(a => (a.Name, a.Hive, a.ApprovalKey, a.ApprovalName)));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(6, true)]
    [InlineData(3, false)]
    [InlineData(7, false)]
    public void Reads_the_state_task_manager_wrote(byte state, bool enabled)
    {
        _registry.WriteValue(RegistryHive.CurrentUser, Run, "a", "a.exe");
        _registry.WriteValue(RegistryHive.CurrentUser, Approved + "Run", "a", new byte[] { state, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });

        Assert.Equal(enabled, Assert.Single(List()).Enabled);
    }

    [Fact]
    public void Turning_off_and_on_keeps_the_entry()
    {
        _registry.WriteValue(RegistryHive.CurrentUser, Run, "a", "a.exe");

        StartupApps.SetEnabled(_registry, List()[0], enabled: false);
        Assert.False(Assert.Single(List()).Enabled);
        var data = Assert.IsType<byte[]>(_registry.ReadValue(RegistryHive.CurrentUser, Approved + "Run", "a"));
        Assert.Equal(12, data.Length);
        Assert.Equal(DateTime.UtcNow, DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 4)), TimeSpan.FromMinutes(1));

        StartupApps.SetEnabled(_registry, List()[0], enabled: true);
        Assert.True(Assert.Single(List()).Enabled);
        Assert.Equal("a.exe", _registry.ReadValue(RegistryHive.CurrentUser, Run, "a"));
    }

    [Fact]
    public void Lists_packaged_apps_that_are_installed_and_not_set_by_a_policy()
    {
        AddPackaged("Contoso.Chat_1", "ChatTask", 2);
        AddPackaged("Two_1", "a", 1);
        AddPackaged("Two_1", "b", 0);
        AddPackaged("Gone_1", "Task", 2);
        AddPackaged("PolicyOff_1", "Task", 3);
        AddPackaged("PolicyOn_1", "Task", 4);
        AddPackaged("NoNumber_1", "Schemas", "2");
        _registry.WriteValue(RegistryHive.CurrentUser, Packaged + @"NoState_1\HAM", "Other", 2);

        Assert.Equal(
            [
                ("Name of Contoso.Chat_1", true, "Store app - Contoso"),
                ("Name of Two_1 (a)", false, "Store app"),
                ("Name of Two_1 (b)", false, "Store app"),
            ],
            List().Select(a => (a.Name, a.Enabled, StartupApps.Describe(a))));
    }

    [Fact]
    public void A_packaged_app_that_cannot_be_read_does_not_hide_the_others()
    {
        AddPackaged("Contoso.Chat_1", "ChatTask", 2);
        AddPackaged("Locked_1", "Task", 2);
        _registry.Hides = path => path.Contains("Locked_1");

        Assert.Equal("Name of Contoso.Chat_1", Assert.Single(List()).Name);
    }

    [Fact]
    public void Turning_a_packaged_app_off_keeps_it_from_turning_itself_on()
    {
        AddPackaged("Contoso.Chat_1", "ChatTask", 2);

        StartupApps.SetEnabled(_registry, List()[0], enabled: false);
        Assert.False(Assert.Single(List()).Enabled);
        Assert.Equal(1, _registry.ReadValue(RegistryHive.CurrentUser, Packaged + @"Contoso.Chat_1\ChatTask", "State"));

        StartupApps.SetEnabled(_registry, List()[0], enabled: true);
        Assert.True(Assert.Single(List()).Enabled);
        Assert.Equal(2, _registry.ReadValue(RegistryHive.CurrentUser, Packaged + @"Contoso.Chat_1\ChatTask", "State"));
    }

    [Theory]
    [InlineData(@"""C:\My App\app.exe"" /background", @"C:\My App\app.exe")]
    [InlineData(@"C:\My App\app.EXE --hidden", @"C:\My App\app.EXE")]
    [InlineData(@"C:\my.exe.files\app.exe", @"C:\my.exe.files\app.exe")]
    [InlineData(@"C:\Startup\app.lnk", null)]
    [InlineData("\"", null)]
    public void Finds_the_program_in_a_command(string command, string? expected) =>
        Assert.Equal(expected, StartupApps.ExecutablePath(command));

    [SystemFact]
    public void Startup_app_can_be_turned_off_and_on_in_the_real_registry()
    {
        var registry = new SystemRegistry();
        var name = "KASPAR test " + Guid.NewGuid().ToString("N");
        registry.WriteValue(RegistryHive.CurrentUser, Run, name, @"%windir%\System32\notepad.exe /x");
        try
        {
            StartupApp Find() => StartupApps.List().Single(a => a.Name == name);
            Assert.True(Find().Enabled);
            Assert.Contains("Microsoft", StartupApps.Describe(Find()));

            StartupApps.SetEnabled(Find(), enabled: false);
            Assert.False(Find().Enabled);

            StartupApps.SetEnabled(Find(), enabled: true);
            Assert.True(Find().Enabled);
        }
        finally
        {
            registry.DeleteValue(RegistryHive.CurrentUser, Run, name);
            registry.DeleteValue(RegistryHive.CurrentUser, Approved + "Run", name);
        }
    }
}
