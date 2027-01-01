using System.Net.NetworkInformation;
using KASPAR.Models;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// The changes made with the tools that KASPAR knows how to take back, so they can be undone together with the tweaks: services
/// that are off, the version Windows stays on, the region and the DNS servers. Each is listed only while it is still in place.
/// </summary>
internal static class ToolChanges
{
    public static IReadOnlyList<ScriptDefinition> Find() => Find(
        new SystemRegistry(), OriginalValueStore.Default, DnsServers.ConnectedAdapters,
        (adapter, setting) =>
        {
            DnsServers.Set(adapter, setting);
            DnsServers.ForgetAnswers();
        },
        (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(2)));

    /// <returns>Entries whose Revert takes the change back. The description says what is there afterwards.</returns>
    internal static IReadOnlyList<ScriptDefinition> Find(
        IRegistry registry, OriginalValueStore originals, Func<IReadOnlyList<DnsAdapter>> adapters,
        Action<DnsAdapter, DnsSetting> setDns, PcBackup.Runner run)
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
        return changes;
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
