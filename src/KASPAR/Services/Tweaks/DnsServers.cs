using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>The DNS servers set by hand for one network adapter. Empty means automatic: Windows uses those of the network.</summary>
internal sealed record DnsSetting(string Ipv4, string Ipv6)
{
    public static DnsSetting Automatic { get; } = new("", "");
    public bool IsAutomatic => this == Automatic;
    public override string ToString() => string.Join(",", new[] { Ipv4, Ipv6 }.Where(s => s.Length > 0)).Replace(",", ", ");

    /// <summary>For <see cref="OriginalValueStore"/>; keeps the two kinds apart.</summary>
    internal string ToSaved() => $"{Ipv4}|{Ipv6}";
    internal static DnsSetting? FromSaved(string? text) => text?.Split('|') is [var ipv4, var ipv6] ? new(ipv4, ipv6) : null;
}

/// <param name="EncryptedUrl">Where the same servers answer over HTTPS.</param>
internal sealed record DnsProvider(
    string Name, string Description, string EncryptedUrl, IReadOnlyList<string> Ipv4, IReadOnlyList<string> Ipv6)
{
    public DnsSetting Setting => new(string.Join(",", Ipv4), string.Join(",", Ipv6));
}

/// <param name="Name">As in Windows, for example "Wi-Fi".</param>
internal sealed record DnsAdapter(Guid Id, string Name, bool HasIpv6, DnsSetting Setting)
{
    /// <summary>The part of a setting that this adapter uses.</summary>
    public DnsSetting Used(DnsSetting setting) => HasIpv6 ? setting : setting with { Ipv6 = "" };
}

/// <summary>Reads and changes the DNS servers of the network adapters that are connected right now.</summary>
internal static class DnsServers
{
    /// <summary>Sets the servers of one adapter, separated by commas; an empty text means automatic.</summary>
    internal delegate void Writer(Guid adapter, bool ipv6, string servers);

    public static IReadOnlyList<DnsProvider> Providers { get; } =
    [
        new("Cloudflare", "Fast, blocks nothing", "https://cloudflare-dns.com/dns-query",
            ["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111", "2606:4700:4700::1001"]),
        new("Cloudflare Security", "Blocks sites with malware", "https://security.cloudflare-dns.com/dns-query",
            ["1.1.1.2", "1.0.0.2"], ["2606:4700:4700::1112", "2606:4700:4700::1002"]),
        new("Quad9", "Blocks sites with malware, run by a non-profit", "https://dns.quad9.net/dns-query",
            ["9.9.9.9", "149.112.112.112"], ["2620:fe::fe", "2620:fe::9"]),
        new("AdGuard", "Blocks ads and trackers in all programs", "https://dns.adguard-dns.com/dns-query",
            ["94.140.14.14", "94.140.15.15"], ["2a10:50c0::ad1:ff", "2a10:50c0::ad2:ff"]),
        new("Google", "Blocks nothing", "https://dns.google/dns-query",
            ["8.8.8.8", "8.8.4.4"], ["2001:4860:4860::8888", "2001:4860:4860::8844"]),
    ];

    /// <summary>Ethernet and Wi-Fi adapters with a way to the internet. VPNs are left out, they bring their own servers.</summary>
    public static IReadOnlyList<DnsAdapter> ConnectedAdapters()
    {
        var registry = new SystemRegistryReader();
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                    or NetworkInterfaceType.Wireless80211
                && n.GetIPProperties().GatewayAddresses.Count > 0
                && Guid.TryParse(n.Id, out _))
            .Select(n =>
            {
                var id = Guid.Parse(n.Id);
                return new DnsAdapter(id, n.Name, n.Supports(NetworkInterfaceComponent.IPv6), Read(registry, id));
            })
            .ToList();
    }

    internal static DnsSetting Read(IRegistryReader registry, Guid adapter)
    {
        string Servers(string stack)
        {
            var path = $@"SYSTEM\CurrentControlSet\Services\{stack}\Parameters\Interfaces\{adapter:B}";
            // Windows 11 keeps the servers of a single Wi-Fi network in ProfileNameServer, and they win.
            foreach (var name in new[] { "ProfileNameServer", "NameServer" })
            {
                if (registry.ReadValue(RegistryHive.LocalMachine, path, name) is string text && Normalize(text) is { Length: > 0 } servers)
                {
                    return servers;
                }
            }
            return "";
        }
        return new DnsSetting(Servers("Tcpip"), Servers("Tcpip6"));
    }

    /// <summary>Windows accepts commas and spaces between the servers.</summary>
    private static string Normalize(string servers) =>
        string.Join(",", servers.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Reads servers a person typed, or returns null and says what is wrong.</summary>
    public static DnsSetting? Parse(string text, out string problem)
    {
        List<string> ipv4 = [], ipv6 = [];
        foreach (var part in text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            // .NET also takes 1.1 for 1.0.0.1, and brackets or a % that Windows does not want here.
            if (!IPAddress.TryParse(part, out var address) || part.IndexOfAny(['[', '%']) >= 0
                || (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != part))
            {
                problem = $"{part} is not an IP address.";
                return null;
            }
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.Broadcast)
                || address.IsIPv6Multicast || address.IsIPv4MappedToIPv6)
            {
                problem = $"{part} cannot be a server.";
                return null;
            }
            var servers = address.AddressFamily == AddressFamily.InterNetwork ? ipv4 : ipv6;
            if (!servers.Contains(address.ToString()))
            {
                servers.Add(address.ToString());
            }
        }
        // Without one, an adapter that has no IPv6 would silently become automatic.
        problem = ipv4.Count == 0 ? "Enter at least one IPv4 address, such as 192.168.1.5." : "";
        return ipv4.Count == 0 ? null : new DnsSetting(string.Join(",", ipv4), string.Join(",", ipv6));
    }

    /// <summary>The provider an adapter uses, or null for automatic and for any other servers.</summary>
    public static DnsProvider? ProviderOf(DnsAdapter adapter) => Providers.FirstOrDefault(p =>
        string.Equals(p.Setting.Ipv4, adapter.Setting.Ipv4, StringComparison.OrdinalIgnoreCase)
        && (!adapter.HasIpv6 || string.Equals(p.Setting.Ipv6, adapter.Setting.Ipv6, StringComparison.OrdinalIgnoreCase)));

    /// <summary>The servers the user had set before KASPAR changed them, or null if there were none.</summary>
    public static DnsSetting? Earlier(DnsAdapter adapter, OriginalValueStore originals)
    {
        var ipv4 = originals.Find(Id(adapter, ipv6: false))?.Text;
        var ipv6 = originals.Find(Id(adapter, ipv6: true))?.Text;
        return ipv4 is null && ipv6 is null ? null : new DnsSetting(ipv4 ?? "", ipv6 ?? "");
    }

    /// <summary>
    /// What the adapter used before KASPAR changed it, which can also be automatic. Null if KASPAR did not change it, or if
    /// the servers were changed elsewhere since.
    /// </summary>
    public static DnsSetting? Before(DnsAdapter adapter, OriginalValueStore originals) =>
        DnsSetting.FromSaved(originals.Find(ChosenId(adapter))?.Text) == adapter.Used(adapter.Setting)
            ? DnsSetting.FromSaved(originals.Find(BeforeId(adapter))?.Text)
            : null;

    /// <summary>Whether <see cref="Before"/> may know something, without asking Windows for the adapters.</summary>
    public static bool HasBefore(OriginalValueStore originals) => originals.Ids(BeforePrefix).Count > 0;

    public static void Set(DnsAdapter adapter, DnsSetting setting)
    {
        Set(adapter, setting, Write, OriginalValueStore.Default);
        var now = Read(new SystemRegistryReader(), adapter.Id);
        if (now.Ipv4 != setting.Ipv4 || (adapter.HasIpv6 && now.Ipv6 != setting.Ipv6))
        {
            throw new InvalidOperationException($"Windows still uses other servers for {adapter.Name}: "
                + (now.IsAutomatic ? "automatic" : now.ToString()));
        }
    }

    internal static void Set(DnsAdapter adapter, DnsSetting setting, Writer write, OriginalValueStore originals)
    {
        // A second change must not replace what was there before the first one.
        var before = Before(adapter, originals) ?? adapter.Used(adapter.Setting);
        var chosen = adapter.Used(setting);
        var toSave = new Dictionary<string, SavedValue?>
        {
            [BeforeId(adapter)] = chosen == before ? null : new(null, before.ToSaved()),
            [ChosenId(adapter)] = chosen == before ? null : new(null, chosen.ToSaved()),
        };
        // Servers of the user's own, such as a Pi-hole or those of a company, are hard to find out again.
        if (!adapter.Setting.IsAutomatic && ProviderOf(adapter) is null)
        {
            toSave[Id(adapter, ipv6: false)] = new(null, adapter.Setting.Ipv4);
            toSave[Id(adapter, ipv6: true)] = new(null, adapter.Setting.Ipv6);
        }
        var savedBefore = toSave.Keys.ToDictionary(id => id, originals.Find);
        originals.Save(toSave);

        try
        {
            write(adapter.Id, false, setting.Ipv4);
            // Without this, Windows would go on asking the IPv6 servers of the network.
            if (adapter.HasIpv6)
            {
                write(adapter.Id, true, setting.Ipv6);
            }
        }
        catch (Exception)
        {
            // The user is told that it failed, so the adapter must not be left with new IPv4 and old IPv6 servers.
            PutBack(adapter, write);
            TryForget(originals, savedBefore);
            throw;
        }
    }

    private static void PutBack(DnsAdapter adapter, Writer write)
    {
        foreach (var ipv6 in adapter.HasIpv6 ? new[] { false, true } : [false])
        {
            try
            {
                write(adapter.Id, ipv6, ipv6 ? adapter.Setting.Ipv6 : adapter.Setting.Ipv4);
            }
            catch (Exception)
            {
                // The reason the change failed matters more.
            }
        }
    }

    private static void TryForget(OriginalValueStore originals, Dictionary<string, SavedValue?> savedBefore)
    {
        try
        {
            originals.Save(savedBefore);
        }
        catch (IOException)
        {
            // Harmless: what was saved only counts while the adapter uses the servers that were chosen.
        }
    }

    /// <summary>Clears the answers Windows has saved. Not worth an error: they expire by themselves.</summary>
    public static void ForgetAnswers()
    {
        try
        {
            SystemCommand.Run("ipconfig.exe", "/flushdns", TimeSpan.FromSeconds(30));
        }
        catch (Exception)
        {
        }
    }

    private static string Id(DnsAdapter adapter, bool ipv6) => $@"DNS\{adapter.Id:B}\{(ipv6 ? "IPv6" : "IPv4")}";

    private const string BeforePrefix = @"DNS before\";

    private static string BeforeId(DnsAdapter adapter) => $"{BeforePrefix}{adapter.Id:B}";

    private static string ChosenId(DnsAdapter adapter) => $@"DNS chosen\{adapter.Id:B}";

    // ─── Windows ────────────────────────────────────────────────────────────

    private static void Write(Guid adapter, bool ipv6, string servers)
    {
        const ulong onlyIpv6 = 0x0001, nameServer = 0x0002, profileNameServer = 0x0200; // DNS_SETTING_*
        var stack = ipv6 ? onlyIpv6 : 0;
        // The servers of a single Wi-Fi network would win over the ones set here.
        Set(new DnsInterfaceSettings { Flags = stack | profileNameServer, ProfileNameServer = "" }, required: false);
        Set(new DnsInterfaceSettings { Flags = stack | nameServer, NameServer = servers }, required: true);

        void Set(DnsInterfaceSettings settings, bool required)
        {
            settings.Version = 1;
            uint error;
            try
            {
                error = SetInterfaceDnsSettings(adapter, ref settings);
            }
            catch (EntryPointNotFoundException)
            {
                throw new PlatformNotSupportedException("This needs Windows 10 version 2004 or newer.");
            }
            if (required && error != 0)
            {
                throw new InvalidOperationException(error == 5
                    ? "Access denied - run KASPAR as administrator."
                    : $"Windows did not accept the {(ipv6 ? "IPv6" : "IPv4")} servers (error {error}).");
            }
        }
    }

    /// <summary>DNS_INTERFACE_SETTINGS</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DnsInterfaceSettings
    {
        public uint Version;
        public ulong Flags;
        public string? Domain;
        public string? NameServer;
        public string? SearchList;
        public uint RegistrationEnabled;
        public uint RegisterAdapterName;
        public uint EnableLlmnr;
        public uint QueryAdapterName;
        public string? ProfileNameServer;
    }

    [DllImport("iphlpapi.dll", CharSet = CharSet.Unicode)]
    private static extern uint SetInterfaceDnsSettings(Guid adapter, ref DnsInterfaceSettings settings);
}
