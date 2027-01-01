using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using KASPAR.Models;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// The changes made with the tools that KASPAR knows how to take back, so they can be undone together with the tweaks: services
/// that are off, paused updates, the version Windows stays on, the region, the DNS servers, the power plan, what may wake the
/// PC, Windows features, and the switches for startup apps, app permissions and right-click menu items. Each is listed only
/// while it is still in place.
/// </summary>
internal static class ToolChanges
{
    /// <summary>What Windows is asked for and told about power plans, waking up and features.</summary>
    internal sealed record PowerAndFeatures(
        Func<IReadOnlyList<PowerPlanInfo>> Plans, Action<Guid> ActivatePlan, Action<BasePowerPlan> RestorePlan,
        Func<Guid, WakeTimers> Timers, Action<Guid, WakeTimers> SetTimers,
        Func<IReadOnlyList<WakeDevice>> Devices, Action<string, bool> SetDevice,
        Func<IReadOnlyList<FeatureState>> Features, Func<OptionalFeature, bool, bool> SetFeature);

    public static IReadOnlyList<ScriptDefinition> Find() => Find(
        new SystemRegistry(), OriginalValueStore.Default, DnsServers.ConnectedAdapters,
        (adapter, setting) =>
        {
            DnsServers.Set(adapter, setting);
            DnsServers.ForgetAnswers();
        },
        StartupApps.List,
        (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(2)),
        new PowerAndFeatures(
            PowerPlanManager.List, PowerPlanManager.Activate, PowerPlanManager.Restore, SleepWake.Timers, SleepWake.SetTimers,
            SleepWake.Devices, SleepWake.SetDevice, OptionalFeatures.List, (feature, on) => OptionalFeatures.Set(feature, on, _ => { })));

    /// <returns>Entries whose Revert takes the change back. The description says what is there afterwards.</returns>
    internal static IReadOnlyList<ScriptDefinition> Find(
        IRegistry registry, OriginalValueStore originals, Func<IReadOnlyList<DnsAdapter>> adapters,
        Action<DnsAdapter, DnsSetting> setDns, Func<IReadOnlyList<StartupApp>> startupApps, PcBackup.Runner run,
        PowerAndFeatures system)
    {
        var changes = WindowsServices.TurnedOff(registry, originals)
            .Select(service => Change("service-" + service.Name, $"Background Services: {service.Name}", "On", () =>
            {
                if (WindowsServices.PutBack(service, registry, originals, run))
                {
                    throw new NotVisibleYetException("It starts after a restart.");
                }
            }))
            .ToList();

        // Before the features, because Windows downloads some of them with its updates.
        if (WindowsUpdates.PausedByKaspar(registry, originals, DateTimeOffset.Now) is { } pause)
        {
            changes.Add(Change("update-pause", $"Windows Updates: Paused until {WindowsUpdates.DayOf(pause.Until)}",
                pause.Before is { } earlier ? $"Paused until {WindowsUpdates.DayOf(earlier)}" : "Not paused",
                () => WindowsUpdates.UndoPause(registry, originals, DateTimeOffset.Now)));
        }

        if (WindowsUpdates.LockedByKaspar(registry, originals) is { } locked)
        {
            changes.Add(Change("windows-version", $"Windows Updates: Stay on {locked}", "As before",
                () => WindowsUpdates.Unlock(locked, registry, originals)));
        }

        if (DeviceSetupRegionManager.Earlier(registry, originals) is { } region)
        {
            changes.Add(Change("region", "Device Setup Region", region.Name, () =>
            {
                if (!DeviceSetupRegionManager.Apply(region, registry, originals))
                {
                    throw new UnauthorizedAccessException();
                }
            }));
        }

        foreach (var adapter in DnsServers.HasBefore(originals) ? Connected(adapters) : [])
        {
            if (DnsServers.Before(adapter, originals) is { } before)
            {
                var name = before.IsAutomatic ? "Automatic"
                    : DnsServers.ProviderOf(adapter with { Setting = before })?.Name ?? before.ToString();
                changes.Add(Change($"dns-{adapter.Id}", $"DNS Servers: {adapter.Name}", name, () => setDns(adapter, before)));
            }
        }

        changes.AddRange(Startup(originals, startupApps).Select(app => Change(
            $"startup-{app.Hive}-{app.TaskPath ?? $@"{app.ApprovalKey}\{app.ApprovalName}"}", $"Startup Apps: {app.Name}",
            app.Enabled ? "Off" : "On", () => StartupApps.SetEnabled(app, !app.Enabled, registry, originals, run))));

        changes.AddRange(AppPermissions.Changed(registry, originals).Select(p =>
            Change("permission-" + p.Key, $"App Permissions: {p.Label}", p.Before, p.PutBack)));

        changes.AddRange(ContextMenuItems.Changed(registry, originals).Select(item => Change(
            $"menu-{item.Name}-{item.Shown}", $"Right-Click Menu Items: {item.Name}", item.Shown ? "Shown" : "Hidden", () =>
            {
                ContextMenuItems.SetShown(registry, originals, item, item.Shown);
                if (item.Classes.Count > 0)
                {
                    // Explorer reads the list of blocked classes only once.
                    throw new NotVisibleYetException("Restart Explorer or sign in again to see it.");
                }
            })));

        changes.AddRange(Power(originals, system));
        changes.AddRange(OrNothing(() => OptionalFeatures.Changed(originals, system.Features)).Select(f => Change(
            "feature-" + f.Feature.Id, $"Windows Features: {f.Feature.Name}", f.IsOn ? "Off" : "On", () =>
            {
                if (OptionalFeatures.Set(f, !f.IsOn, originals, system.SetFeature))
                {
                    throw new NotVisibleYetException("Restart the PC to finish.");
                }
            })));
        return changes;
    }

    private static IEnumerable<ScriptDefinition> Power(OriginalValueStore originals, PowerAndFeatures system)
    {
        foreach (var (plan, name) in OrNothing(() => PowerPlanManager.Deleted(originals, system.Plans)))
        {
            yield return Change($"plan-{plan}", $"Power Plan Manager: {name} deleted", "Back with the settings of Windows",
                () => PowerPlanManager.RestoreDeleted(plan, originals, system.Plans, system.RestorePlan));
        }

        // Before the plan is switched back, while the names still fit what the user sees now.
        foreach (var (plan, before) in OrNothing(() => SleepWake.ChangedTimers(originals, system.Plans, system.Timers)))
        {
            yield return Change($"timers-{plan.Guid}", $"Sleep & Battery: Timers of programs and tasks ({plan.Name})",
                before.IsOn ? "On" : "Off",
                () => SleepWake.SetTimers(plan.Guid, before, originals, system.Timers, system.SetTimers));
        }

        foreach (var device in OrNothing(() => SleepWake.ChangedDevices(originals, system.Devices)))
        {
            yield return Change($"wake-{device.Name}", $"Sleep & Battery: {device.Name}", device.CanWake ? "Off" : "On",
                () => SleepWake.SetDevice(device, !device.CanWake, originals, system.SetDevice));
        }

        foreach (var (active, before) in OrNothing(() =>
            PowerPlanManager.Switched(originals, system.Plans) is { } switched ? [switched] : Array.Empty<(PowerPlanInfo, PowerPlanInfo)>()))
        {
            yield return Change("power-plan", $"Power Plan Manager: {active.Name}", before.Name, () => PowerPlanManager.SwitchBack(
                active, before, originals, system.Plans, system.ActivatePlan, system.RestorePlan));
        }
    }

    /// <summary>If Windows does not answer, everything else can still be undone.</summary>
    private static IReadOnlyList<T> OrNothing<T>(Func<IReadOnlyList<T>> find)
    {
        try
        {
            return find();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            return [];
        }
    }

    /// <summary>Without the list of programs everything else can still be undone.</summary>
    private static IReadOnlyList<StartupApp> Startup(OriginalValueStore originals, Func<IReadOnlyList<StartupApp>> list)
    {
        try
        {
            return StartupApps.Changed(originals, list);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or COMException)
        {
            return [];
        }
    }

    /// <summary>Without the list of networks everything else can still be undone.</summary>
    private static IReadOnlyList<DnsAdapter> Connected(Func<IReadOnlyList<DnsAdapter>> adapters)
    {
        try
        {
            return adapters();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    private static ScriptDefinition Change(string id, string name, string afterwards, Action undo) => new()
    {
        Id = id,
        Name = name,
        Description = afterwards,
        Tag = ScriptTag.Safe,
        Revert = undo,
    };
}
