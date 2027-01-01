using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class ToolChangesTests : IDisposable
{
    private const string Services = @"SYSTEM\CurrentControlSet\Services\";
    private readonly string _dir = Directory.CreateTempSubdirectory("kaspar").FullName;
    private readonly FakeRegistry _registry = new();
    private readonly List<string> _commands = [];
    private readonly Dictionary<string, int> _exitCodes = [];
    private DnsAdapter _adapter = new(Guid.NewGuid(), "Wi-Fi", true, DnsSetting.Automatic);

    private OriginalValueStore Originals => new(Path.Combine(_dir, "original.json"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private int Run(string tool, string arguments)
    {
        _commands.Add($"{tool} {arguments}");
        var code = _exitCodes.GetValueOrDefault($"{tool} {arguments}");
        if (code == 0 && arguments.Split(' ') is ["config", var id, "start=", var start])
        {
            _registry.Values[(RegistryHive.LocalMachine, Services + id, "Start")] = start switch { "disabled" => 4, "demand" => 3, _ => 2 };
        }
        return code;
    }

    private void SetDns(DnsAdapter adapter, DnsSetting setting)
    {
        DnsServers.Set(adapter, setting, (_, _, _) => { }, Originals);
        _adapter = adapter with { Setting = setting };
    }

    private IReadOnlyList<ScriptDefinition> Find() => ToolChanges.Find(_registry, Originals, () => [_adapter], SetDns, () => Startup, Run);

    private static WindowsService Service(string name) => WindowsServices.Known.Single(s => s.Name == name);

    private void Install(string id, int start) => _registry.Values[(RegistryHive.LocalMachine, Services + id, "Start")] = start;

    [Fact]
    public void Nothing_is_listed_on_a_PC_that_KASPAR_did_not_change()
    {
        Install("Fax", 4);
        _registry.Values[(RegistryHive.LocalMachine, WindowsUpdates.PolicyPath, "TargetReleaseVersion")] = 1;
        _registry.Values[(RegistryHive.LocalMachine, WindowsUpdates.PolicyPath, "TargetReleaseVersionInfo")] = "23H2";
        _adapter = _adapter with { Setting = DnsServers.Providers[0].Setting };

        // The networks are not even asked for.
        Assert.Empty(ToolChanges.Find(_registry, Originals, () => throw new InvalidOperationException(), SetDns,
            () => throw new InvalidOperationException(), Run));
    }

    // ─── Switches ───────────────────────────────────────────────────────────

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Camera = AppPermissions.ConsentStore + @"\webcam";
    private const string Verb = @"Software\Classes\*\shell\app";
    private const string Class = "{23170F69-40C1-278A-1000-000100020000}";
    private readonly List<StartupApp> _tasks = [];

    private IReadOnlyList<StartupApp> Startup => StartupApps.List(_registry, "", "", _ => null, _tasks);

    private void Turn(string app, bool on) => StartupApps.SetEnabled(Startup.Single(a => a.Name == app), on, _registry, Originals, Run);

    private void Allow(string key, bool allowed) =>
        AppPermissions.SetAllowed(_registry, Originals, new PermissionSwitch("", !allowed, key), "Camera for " + key[(key.LastIndexOf('\\') + 1)..], allowed);

    private static ContextMenuItem MenuItem(params string[] classes) => new("App", "", true, classes, [(RegistryHive.LocalMachine, Verb)]);

    private void Show(bool shown, params string[] classes) => ContextMenuItems.SetShown(_registry, Originals, MenuItem(classes), shown);

    [Fact]
    public void Startup_apps_go_back_to_how_they_were()
    {
        _registry.WriteValue(RegistryHive.CurrentUser, RunKey, "Chat", "chat.exe");
        _registry.WriteValue(RegistryHive.LocalMachine, RunKey, "Sync", "sync.exe");
        StartupApps.SetEnabled(_registry, Startup.Single(a => a.Name == "Sync"), false);
        var task = new StartupApp("Updater", "u.exe", true, RegistryHive.LocalMachine, "", "") { TaskPath = @"\Updater" };
        _tasks.Add(task);

        Turn("Chat", false);
        Turn("Sync", true);
        Turn("Updater", false);
        _tasks[0] = task with { Enabled = false };

        var changes = Find();
        Assert.Equal([("Startup Apps: Chat", "On"), ("Startup Apps: Sync", "Off"), ("Startup Apps: Updater", "On")],
            changes.Select(c => (c.Name, c.Description)));
        foreach (var change in changes)
        {
            change.Revert!();
        }

        Assert.Equal(@"schtasks.exe /change /tn ""\Updater"" /enable", _commands[^1]);
        Assert.Equal([true, false], Startup.Take(2).Select(a => a.Enabled));
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void A_startup_app_that_was_uninstalled_is_not_listed()
    {
        _registry.WriteValue(RegistryHive.CurrentUser, RunKey, "Chat", "chat.exe");
        Turn("Chat", false);
        _registry.DeleteValue(RegistryHive.CurrentUser, RunKey, "Chat");

        Assert.Empty(Find());
    }

    [Fact]
    public void A_switch_that_Windows_refused_is_not_remembered()
    {
        _tasks.Add(new StartupApp("Updater", "u.exe", true, RegistryHive.LocalMachine, "", "") { TaskPath = @"\Updater" });
        _exitCodes[@"schtasks.exe /change /tn ""\Updater"" /disable"] = 1;

        Assert.Throws<InvalidOperationException>(() => Turn("Updater", false));
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void App_permissions_go_back_to_how_they_were()
    {
        _registry.WriteValue(RegistryHive.CurrentUser, Camera + @"\Chat", "Value", "Prompt");
        Allow(Camera, false); // had no value, so it was on
        Allow(Camera + @"\Chat", true);

        var changes = Find();
        Assert.Equal([("App Permissions: Camera for webcam", "On"), ("App Permissions: Camera for Chat", "Ask first")],
            changes.Select(c => (c.Name, c.Description)));
        foreach (var change in changes)
        {
            change.Revert!();
        }

        Assert.Equal("Allow", _registry.ReadValue(RegistryHive.CurrentUser, Camera, "Value"));
        Assert.Equal("Prompt", _registry.ReadValue(RegistryHive.CurrentUser, Camera + @"\Chat", "Value"));
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void A_permission_that_was_changed_back_is_not_listed()
    {
        Allow(Camera, false);
        Allow(Camera, true);
        Assert.Empty(Originals.Ids(""));

        Allow(Camera, false);
        _registry.WriteValue(RegistryHive.CurrentUser, Camera, "Value", "Allow"); // in Windows Settings
        Assert.Empty(Find());
    }

    [Fact]
    public void Menu_items_come_back_except_for_parts_that_were_hidden_before()
    {
        const string second = "{11111111-2222-3333-4444-555555555555}";
        _registry.WriteValue(RegistryHive.LocalMachine, Verb + @"\command", "", "app.exe");
        _registry.WriteValue(RegistryHive.CurrentUser, ContextMenuItems.Blocked, second, "");
        Show(false, Class, second);

        var change = Assert.Single(Find());
        Assert.Equal(("Right-Click Menu Items: App", "Shown"), (change.Name, change.Description));
        // Explorer has to read the list of blocked classes again.
        Assert.Throws<NotVisibleYetException>(change.Revert!);

        Assert.Equal([second], _registry.ValueNames(RegistryHive.CurrentUser, ContextMenuItems.Blocked));
        Assert.Null(_registry.ReadValue(RegistryHive.LocalMachine, Verb, ContextMenuItems.Disabled));
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void A_hidden_command_of_an_uninstalled_program_is_not_listed()
    {
        _registry.WriteValue(RegistryHive.LocalMachine, Verb + @"\command", "", "app.exe");
        Show(false);
        Assert.Single(Find());

        _registry.DeleteValue(RegistryHive.LocalMachine, Verb + @"\command", "");
        Assert.Empty(Find());
    }

    [Fact]
    public void Every_change_is_listed_once_and_gone_after_it_was_undone()
    {
        Install("DiagTrack", 2);
        WindowsServices.Set(Service("Telemetry"), false, _registry, Originals, Run);
        WindowsUpdates.Lock(new WindowsVersion("Windows 11", "24H2"), _registry, Originals);
        _registry.WriteValue(RegistryHive.CurrentUser, @"Control Panel\International\Geo", "Name", "CZ");
        DeviceSetupRegionManager.Apply(CountryRegions.All.Single(c => c.Name == "Ireland"), _registry, Originals);
        SetDns(_adapter, DnsServers.Providers[0].Setting);

        var changes = Find();
        Assert.Equal(
        [
            ("Background Services: Telemetry", "On"), ("Windows Updates: Stay on Windows 11 24H2", "As before"),
            ("Device Setup Region", "Czech Republic"), ("DNS Servers: Wi-Fi", "Automatic"),
        ], changes.Select(c => (c.Name, c.Description)));

        foreach (var change in changes)
        {
            change.Revert!();
        }

        Assert.Empty(Find());
        Assert.Equal("auto", WindowsServices.CurrentStart(_registry, "DiagTrack"));
        Assert.Null(WindowsUpdates.Locked(_registry));
        Assert.Equal("Czech Republic", DeviceSetupRegionManager.Current(_registry)?.Name);
        Assert.Equal(DnsSetting.Automatic, _adapter.Setting);
    }

    [Fact]
    public void What_was_changed_elsewhere_since_is_left_alone()
    {
        Install("DiagTrack", 2);
        WindowsServices.Set(Service("Telemetry"), false, _registry, Originals, Run);
        Install("DiagTrack", 3);
        SetDns(_adapter, DnsServers.Providers[0].Setting);
        _adapter = _adapter with { Setting = new DnsSetting("192.168.1.5", "") };

        Assert.Empty(Find());
    }

    [Fact]
    public void A_service_of_a_group_that_was_off_before_stays_off()
    {
        Install("XblAuthManager", 4);
        Install("XblGameSave", 3);
        WindowsServices.Set(Service("Xbox"), false, _registry, Originals, Run);

        Assert.Single(Find()).Revert!();

        Assert.Equal("disabled", WindowsServices.CurrentStart(_registry, "XblAuthManager"));
        Assert.Equal("demand", WindowsServices.CurrentStart(_registry, "XblGameSave"));
    }

    [Fact]
    public void A_service_that_does_not_start_yet_is_no_failure()
    {
        Install("DiagTrack", 2);
        WindowsServices.Set(Service("Telemetry"), false, _registry, Originals, Run);
        _exitCodes["sc.exe start DiagTrack"] = 1058;

        Assert.Throws<NotVisibleYetException>(() => Assert.Single(Find()).Revert!());
        Assert.Empty(Find());
    }

    [Fact]
    public void A_refused_change_stays_listed()
    {
        Install("DiagTrack", 2);
        WindowsServices.Set(Service("Telemetry"), false, _registry, Originals, Run);
        _exitCodes["sc.exe config DiagTrack start= auto"] = 5;

        Assert.Throws<InvalidOperationException>(() => Assert.Single(Find()).Revert!());
        Assert.Single(Find());
    }
}
