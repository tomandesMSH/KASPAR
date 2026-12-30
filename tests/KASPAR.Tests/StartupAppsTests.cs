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
            family => family.StartsWith("Gone") ? null : ("Name of " + family, family.StartsWith("Contoso") ? "Contoso" : ""),
            StartupTasks.List(Path.Combine(_dir, "tasks"), user => user == @"PC\other"));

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

    private void AddTask(string path, string triggers, string settings = "", string command = "app.exe", string arguments = "")
    {
        var file = Path.Combine(_dir, "tasks", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // Windows writes these files in UTF-16.
        File.WriteAllText(file, $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>{triggers}</Triggers>
              <Settings>{settings}</Settings>
              <Actions Context="Author"><Exec><Command>{command}</Command><Arguments>{arguments}</Arguments></Exec></Actions>
            </Task>
            """, System.Text.Encoding.Unicode);
    }

    [Fact]
    public void Lists_scheduled_tasks_that_start_a_program_with_windows()
    {
        AddTask("Čaj", "<LogonTrigger><Enabled>true</Enabled></LogonTrigger>", command: @"C:\My App\app.exe", arguments: "/background");
        AddTask("Contoso/Updater", "<CalendarTrigger /><BootTrigger />", "<Enabled>false</Enabled>");
        AddTask("Mine", @"<LogonTrigger><UserId>PC\me</UserId></LogonTrigger>");
        AddTask("Somebody else", @"<LogonTrigger><UserId>PC\other</UserId></LogonTrigger>");
        AddTask("Trigger off", "<LogonTrigger><Enabled>false</Enabled></LogonTrigger>");
        AddTask("Daily", "<CalendarTrigger />");
        AddTask("No program", "<BootTrigger />", command: "");
        AddTask("Microsoft/Windows/Part of Windows", "<BootTrigger />");
        File.WriteAllText(Path.Combine(_dir, "tasks", "Damaged"), "<Task");

        Assert.Equal(
            [
                (@"\Contoso\Updater", "Updater", "app.exe", false),
                (@"\Mine", "Mine", "app.exe", true),
                (@"\Čaj", "Čaj", @"""C:\My App\app.exe"" /background", true),
            ],
            List().Select(a => (a.TaskPath, a.Name, a.Command, a.Enabled)).OrderBy(a => a.TaskPath, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(@"\OneDrive Startup Task-S-1-5-21-1004336348-1177238915-682003330-1001", "OneDrive Startup Task")]
    [InlineData(@"\Google\Updater 1.0{7E2C9A41-0B6D-4F58-9C13-2D5A8E6F1B70}", "Updater 1.0")]
    [InlineData(@"\{7E2C9A41-0B6D-4F58-9C13-2D5A8E6F1B70}", "{7E2C9A41-0B6D-4F58-9C13-2D5A8E6F1B70}")]
    public void The_name_of_a_task_leaves_out_ids(string path, string expected) =>
        Assert.Equal(expected, StartupTasks.DisplayName(path));

    [Fact]
    public void A_task_is_switched_by_its_path_and_a_failure_is_an_error()
    {
        List<string> calls = [];
        StartupTasks.SetEnabled(@"\My tasks\a", enabled: false, (tool, arguments) => { calls.Add($"{tool} {arguments}"); return 0; });
        StartupTasks.SetEnabled(@"\My tasks\a", enabled: true, (tool, arguments) => { calls.Add($"{tool} {arguments}"); return 0; });
        Assert.Equal(
            [@"schtasks.exe /change /tn ""\My tasks\a"" /disable", @"schtasks.exe /change /tn ""\My tasks\a"" /enable"], calls);

        Assert.Throws<InvalidOperationException>(() => StartupTasks.SetEnabled(@"\a", enabled: true, (_, _) => 1));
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
    public void Scheduled_task_can_be_turned_off_and_on_in_the_real_task_scheduler()
    {
        static int Run(string arguments) => SystemCommand.Run("schtasks.exe", arguments, TimeSpan.FromMinutes(1));
        var name = $@"\KASPAR tëst\{Guid.NewGuid():N}";
        Assert.Equal(0, Run($@"/create /tn ""{name}"" /sc onlogon /tr ""%windir%\System32\notepad.exe /x"""));
        try
        {
            StartupApp Find() => StartupApps.List().Single(a => a.TaskPath == name);
            Assert.True(Find().Enabled);
            Assert.StartsWith("Scheduled task - ", StartupApps.Describe(Find()));
            Assert.Contains("Microsoft", StartupApps.Describe(Find()));

            StartupApps.SetEnabled(Find(), enabled: false);
            Assert.False(Find().Enabled);

            StartupApps.SetEnabled(Find(), enabled: true);
            Assert.True(Find().Enabled);
        }
        finally
        {
            Run($@"/delete /tn ""{name}"" /f");
        }
    }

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
