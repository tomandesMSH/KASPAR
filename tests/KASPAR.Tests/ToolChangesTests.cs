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

    private IReadOnlyList<ScriptDefinition> Find() => ToolChanges.Find(_registry, Originals, () => [_adapter], SetDns, Run);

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
        Assert.Empty(ToolChanges.Find(_registry, Originals, () => throw new InvalidOperationException(), SetDns, Run));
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
