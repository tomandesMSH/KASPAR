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

    private readonly FakeSystem _windows = new();
    private readonly ToolChanges.PowerAndFeatures _system;

    public ToolChangesTests() => _system = _windows.Access;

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

    private IReadOnlyList<ScriptDefinition> Find() => ToolChanges.Find(_registry, Originals, () => [_adapter], SetDns, () => Startup, Run, _system);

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
            () => throw new InvalidOperationException(), Run, new ToolChanges.PowerAndFeatures(
                () => throw new NotSupportedException(), _ => { }, _ => { }, _ => throw new NotSupportedException(), (_, _) => { },
                () => throw new NotSupportedException(), (_, _) => { }, () => throw new NotSupportedException(), (_, _) => false)));
    }

    // ─── Power, waking up, features and updates ─────────────────────────────

    /// <summary>Stands in for powrprof.dll and DISM.</summary>
    private sealed class FakeSystem
    {
        public static readonly PowerPlanInfo Balanced = new(new("381b4222-f694-41f0-9685-ff5bb260df2e"), "Ausbalanciert", true);
        public static readonly PowerPlanInfo Fast = new(new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "Höchstleistung", false);
        public static readonly PowerPlanInfo Own = new(new("11111111-2222-3333-4444-555555555555"), "Mine", false);

        public List<PowerPlanInfo> Plans = [Balanced, Fast, Own];
        public List<BasePowerPlan> Restored = [];
        public Dictionary<Guid, WakeTimers> Timers = new() { [Balanced.Guid] = new(1, 2), [Fast.Guid] = new(1, 1), [Own.Guid] = default };
        public List<WakeDevice> Devices = [new("Mouse", true), new("Network card", false)];
        public Dictionary<string, bool> Features = new() { ["TelnetClient"] = false, ["Recall"] = true };
        public bool NeedsRestart, Refuses;

        public Guid Active => Plans.Single(p => p.IsActive).Guid;

        public ToolChanges.PowerAndFeatures Access => new(
            () => Plans.ToList(), Activate,
            plan =>
            {
                Restored.Add(plan);
                Plans.Add((plan == BasePowerPlan.Balanced ? Balanced : Fast) with { IsActive = false });
            },
            plan => Timers[plan], (plan, timers) => Timers[plan] = timers,
            () => Devices.ToList(), (name, on) => Devices[Devices.FindIndex(d => d.Name == name)] = new(name, on),
            List, (feature, on) =>
            {
                Check();
                Features[feature.Id] = on;
                return NeedsRestart;
            });

        public void Activate(Guid plan)
        {
            Check();
            Assert.Contains(Plans, p => p.Guid == plan);
            Plans = Plans.Select(p => p with { IsActive = p.Guid == plan }).ToList();
        }

        public void Delete(Guid plan) => Plans.RemoveAll(p => p.Guid == plan);

        public IReadOnlyList<FeatureState> List() =>
            Features.Select(f => new FeatureState(OptionalFeatures.Known.Single(k => k.Id == f.Key), f.Value, false)).ToList();

        private void Check()
        {
            if (Refuses) throw new InvalidOperationException("refused");
        }
    }

    private void SwitchPlan(PowerPlanInfo plan) => PowerPlanManager.Switch(plan.Guid, _windows.Active, Originals, _windows.Activate);

    private void DeletePlan(PowerPlanInfo plan) => PowerPlanManager.Delete(plan, Originals, _windows.Delete);

    private void TurnFeature(string id, bool on) =>
        OptionalFeatures.Set(_windows.List().Single(f => f.Feature.Id == id), on, Originals, _system.SetFeature);

    private void UndoAll()
    {
        foreach (var change in Find())
        {
            change.Revert!();
        }
        Assert.Empty(Find());
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void The_power_plan_from_before_the_first_switch_comes_back()
    {
        SwitchPlan(FakeSystem.Fast);
        SwitchPlan(FakeSystem.Own);

        var change = Assert.Single(Find());
        Assert.Equal(("Power Plan Manager: Mine", "Ausbalanciert"), (change.Name, change.Description));
        UndoAll();
        Assert.Equal(FakeSystem.Balanced.Guid, _windows.Active);
    }

    [Fact]
    public void A_power_plan_that_was_switched_back_or_elsewhere_is_not_listed()
    {
        SwitchPlan(FakeSystem.Fast);
        _windows.Activate(FakeSystem.Own.Guid); // in Windows
        Assert.Empty(Find());

        // Now the one chosen in Windows is the one from before.
        SwitchPlan(FakeSystem.Fast);
        Assert.Equal("Mine", Assert.Single(Find()).Description);
        SwitchPlan(FakeSystem.Own);
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void A_refused_switch_keeps_what_was_remembered()
    {
        _windows.Refuses = true;
        Assert.Throws<InvalidOperationException>(() => SwitchPlan(FakeSystem.Fast));
        Assert.Empty(Originals.Ids(""));

        _windows.Refuses = false;
        SwitchPlan(FakeSystem.Fast);
        _windows.Refuses = true;
        Assert.Throws<InvalidOperationException>(() => SwitchPlan(FakeSystem.Own));
        Assert.Equal("Ausbalanciert", Assert.Single(Find()).Description);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the user unticked that the plan comes back, but it is needed to switch
    public void A_deleted_plan_of_Windows_is_restored_once_and_used_again(bool onlySwitch)
    {
        SwitchPlan(FakeSystem.Fast);
        DeletePlan(FakeSystem.Balanced);

        var changes = Find();
        Assert.Equal(["Power Plan Manager: Ausbalanciert deleted", "Power Plan Manager: Höchstleistung"], changes.Select(c => c.Name));
        foreach (var change in changes.Skip(onlySwitch ? 1 : 0))
        {
            change.Revert!();
        }

        Assert.Equal([BasePowerPlan.Balanced], _windows.Restored);
        Assert.Equal(FakeSystem.Balanced.Guid, _windows.Active);
        Assert.Empty(Originals.Ids(""));
    }

    [Fact]
    public void Deleted_plans_that_cannot_come_back_or_are_back_are_not_listed()
    {
        SwitchPlan(FakeSystem.Own);
        SwitchPlan(FakeSystem.Balanced);
        DeletePlan(FakeSystem.Own);
        Assert.Empty(Find());

        DeletePlan(FakeSystem.Fast);
        Assert.Single(Find());
        _system.RestorePlan(BasePowerPlan.HighPerformance);
        Assert.Empty(Find());
    }

    [Fact]
    public void A_deleted_plan_of_the_users_own_cannot_be_switched_back_to()
    {
        _windows.Activate(FakeSystem.Own.Guid);
        SwitchPlan(FakeSystem.Fast);
        DeletePlan(FakeSystem.Own);
        Assert.Empty(Find());
    }

    [Fact]
    public void Wake_timers_come_back_in_the_plan_they_were_changed_in()
    {
        SleepWake.SetTimers(FakeSystem.Balanced.Guid, default, Originals, _system.Timers, _system.SetTimers);
        SwitchPlan(FakeSystem.Fast);

        Assert.Contains(Find(), c => (c.Name, c.Description) == ("Sleep & Battery: Timers of programs and tasks (Ausbalanciert)", "On"));
        UndoAll();
        Assert.Equal(new WakeTimers(1, 2), _windows.Timers[FakeSystem.Balanced.Guid]);
        Assert.Equal(new WakeTimers(1, 1), _windows.Timers[FakeSystem.Fast.Guid]);
    }

    [Fact]
    public void Devices_that_may_wake_the_PC_go_back_unless_they_are_gone()
    {
        SleepWake.SetDevice(_windows.Devices[0], false, Originals, _system.SetDevice);
        SleepWake.SetDevice(_windows.Devices[1], true, Originals, _system.SetDevice);
        Assert.Equal([("Sleep & Battery: Mouse", "On"), ("Sleep & Battery: Network card", "Off")], Find().Select(c => (c.Name, c.Description)));

        var card = _windows.Devices[1];
        _windows.Devices.RemoveAt(1);
        Assert.Single(Find());
        _windows.Devices.Add(card);
        UndoAll();
        Assert.Equal([new("Mouse", true), new("Network card", false)], _windows.Devices);
    }

    [Fact]
    public void Windows_features_go_back_and_say_if_a_restart_is_needed()
    {
        TurnFeature("TelnetClient", true);
        TurnFeature("Recall", false);
        Assert.Equal([("Windows Features: Telnet Client", "Off"), ("Windows Features: Recall", "On")],
            Find().Select(c => (c.Name, c.Description)));

        _windows.NeedsRestart = true;
        Assert.Throws<NotVisibleYetException>(Find()[0].Revert!);
        _windows.NeedsRestart = false;
        UndoAll();
        Assert.Equal([false, true], _windows.Features.Values);
    }

    [Fact]
    public void A_feature_that_Windows_refused_is_not_remembered_and_one_it_refuses_to_undo_stays_listed()
    {
        _windows.Refuses = true;
        Assert.Throws<InvalidOperationException>(() => TurnFeature("Recall", false));
        Assert.Empty(Originals.Ids(""));

        _windows.Refuses = false;
        TurnFeature("Recall", false);
        _windows.Refuses = true;
        Assert.Throws<InvalidOperationException>(Assert.Single(Find()).Revert!);
        Assert.Single(Find());
    }

    [Fact]
    public void Everything_else_is_listed_when_DISM_does_not_answer()
    {
        TurnFeature("Recall", false);
        SwitchPlan(FakeSystem.Fast);

        var changes = ToolChanges.Find(_registry, Originals, () => [], SetDns, () => [], Run,
            _system with { Features = () => throw new TimeoutException() });
        Assert.Equal("power-plan", Assert.Single(changes).Id);
    }

    [Fact]
    public void A_pause_of_updates_ends_or_goes_back_to_the_earlier_one()
    {
        var now = DateTimeOffset.Now;
        WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(7));
        WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(14));
        var change = Assert.Single(Find());
        Assert.Equal(($"Windows Updates: Paused until {WindowsUpdates.DayOf(now.AddDays(14))}", "Not paused"), (change.Name, change.Description));
        UndoAll();
        Assert.Empty(_registry.Values);

        WindowsUpdates.Pause(_registry, now, now.AddDays(3)); // in Windows Settings
        WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(35));
        Assert.Equal($"Paused until {WindowsUpdates.DayOf(now.AddDays(3))}", Assert.Single(Find()).Description);
        UndoAll();
        Assert.Equal(WindowsUpdates.DayOf(now.AddDays(3)), WindowsUpdates.DayOf(WindowsUpdates.PausedUntil(_registry, now)!.Value));
    }

    [Fact]
    public void A_pause_that_is_over_resumed_refused_or_changed_in_Windows_is_not_listed()
    {
        var now = DateTimeOffset.Now;
        WindowsUpdates.Pause(_registry, Originals, now.AddDays(-8), now.AddDays(-1));
        Assert.Empty(Find());

        WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(7));
        WindowsUpdates.Resume(_registry, Originals);
        Assert.Empty(Originals.Ids(""));

        _registry.Refuses = (_, _) => true;
        Assert.Throws<UnauthorizedAccessException>(() => WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(7)));
        Assert.Empty(Originals.Ids(""));
        _registry.Refuses = (_, _) => false;

        WindowsUpdates.Pause(_registry, Originals, now, now.AddDays(7));
        WindowsUpdates.Pause(_registry, now, now.AddDays(21));
        Assert.Empty(Find());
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
