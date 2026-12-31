using System.Net;
using System.Net.Sockets;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class DnsServersTests : IDisposable
{
    private static readonly Guid Id = new("0A1B2C3D-0000-4000-8000-00000000ABCD");
    private static readonly DnsProvider Quad9 = DnsServers.Providers.Single(p => p.Name == "Quad9");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();
    private readonly List<(bool Ipv6, string Servers)> _written = [];

    private OriginalValueStore Store() => new(Path.Combine(_dir, "original.json"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static DnsAdapter Adapter(DnsSetting setting, bool hasIpv6 = true) => new(Id, "Wi-Fi", hasIpv6, setting);

    private void Set(DnsAdapter adapter, DnsSetting setting) =>
        DnsServers.Set(adapter, setting, (_, ipv6, servers) => _written.Add((ipv6, servers)), Store());

    private void Registry(string stack, string name, string value) => _registry.Values[(RegistryHive.LocalMachine,
        $@"SYSTEM\CurrentControlSet\Services\{stack}\Parameters\Interfaces\{{0a1b2c3d-0000-4000-8000-00000000abcd}}", name)] = value;

    [Fact]
    public void Provider_addresses_are_of_the_right_kind()
    {
        Assert.All(DnsServers.Providers, p =>
        {
            Assert.Equal(2, p.Ipv4.Distinct().Count());
            Assert.Equal(2, p.Ipv6.Distinct().Count());
            Assert.All(p.Ipv4, a => Assert.Equal(AddressFamily.InterNetwork, IPAddress.Parse(a).AddressFamily));
            Assert.All(p.Ipv6, a => Assert.Equal(AddressFamily.InterNetworkV6, IPAddress.Parse(a).AddressFamily));
        });
    }

    [Fact]
    public void Missing_and_empty_values_mean_automatic()
    {
        Assert.True(DnsServers.Read(_registry, Id).IsAutomatic);
        Registry("Tcpip", "NameServer", "");
        Registry("Tcpip6", "NameServer", "");
        Assert.True(DnsServers.Read(_registry, Id).IsAutomatic);
    }

    [Fact]
    public void Reads_servers_with_commas_or_spaces()
    {
        Registry("Tcpip", "NameServer", "9.9.9.9 149.112.112.112");
        Registry("Tcpip6", "NameServer", "2620:FE::FE, 2620:fe::9");

        var setting = DnsServers.Read(_registry, Id);

        Assert.Equal("9.9.9.9,149.112.112.112", setting.Ipv4);
        Assert.Equal(Quad9, DnsServers.ProviderOf(Adapter(setting)));
        Assert.Equal("9.9.9.9, 149.112.112.112, 2620:FE::FE, 2620:fe::9", setting.ToString());
    }

    [Fact]
    public void Servers_of_a_single_network_win()
    {
        Registry("Tcpip", "NameServer", "9.9.9.9");
        Registry("Tcpip", "ProfileNameServer", "192.168.1.5");
        Assert.Equal(new DnsSetting("192.168.1.5", ""), DnsServers.Read(_registry, Id));
    }

    [Fact]
    public void A_provider_needs_its_IPv6_servers_too_unless_the_adapter_has_none()
    {
        var onlyIpv4 = Quad9.Setting with { Ipv6 = "" };
        Assert.Null(DnsServers.ProviderOf(Adapter(onlyIpv4)));
        Assert.Equal(Quad9, DnsServers.ProviderOf(Adapter(onlyIpv4, hasIpv6: false)));
    }

    [Fact]
    public void Sets_both_kinds_of_servers_but_IPv6_only_where_it_exists()
    {
        Set(Adapter(DnsSetting.Automatic), Quad9.Setting);
        Assert.Equal([(false, "9.9.9.9,149.112.112.112"), (true, "2620:fe::fe,2620:fe::9")], _written);

        _written.Clear();
        Set(Adapter(Quad9.Setting, hasIpv6: false), DnsSetting.Automatic);
        Assert.Equal([(false, "")], _written);
    }

    [Fact]
    public void The_users_own_servers_are_remembered_through_later_changes()
    {
        var own = new DnsSetting("192.168.1.5", "");
        Assert.Null(DnsServers.Earlier(Adapter(own), Store()));

        Set(Adapter(own), Quad9.Setting);
        Set(Adapter(Quad9.Setting), DnsServers.Providers[0].Setting);
        Set(Adapter(DnsServers.Providers[0].Setting), DnsSetting.Automatic);

        Assert.Equal(own, DnsServers.Earlier(Adapter(DnsSetting.Automatic), Store()));
    }

    [Fact]
    public void Nothing_is_changed_if_the_users_own_servers_cannot_be_saved()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "original.json")); // a folder where the file should be
        Assert.ThrowsAny<IOException>(() => Set(Adapter(new DnsSetting("192.168.1.5", "")), Quad9.Setting));
        Assert.Empty(_written);
    }

    [Theory]
    [InlineData("192.168.1.5", "192.168.1.5", "")]
    [InlineData(" 192.168.1.5;10.0.0.1\r\nFD00::5, 192.168.1.5 ", "192.168.1.5,10.0.0.1", "fd00::5")]
    [InlineData("127.0.0.1 ::1", "127.0.0.1", "::1")]
    public void Typed_servers_are_sorted_into_both_kinds(string text, string ipv4, string ipv6) =>
        Assert.Equal(new DnsSetting(ipv4, ipv6), DnsServers.Parse(text, out _));

    /// <summary>.NET reads some of these as addresses that nobody meant.</summary>
    [Theory]
    [InlineData("", "at least one IPv4")]
    [InlineData("fd00::5", "at least one IPv4")]
    [InlineData("1.1", "1.1 is not")]
    [InlineData("8", "8 is not")]
    [InlineData("192.168.1.05", "192.168.1.05 is not")]
    [InlineData("192.168.1.5 dns.example.com", "dns.example.com is not")]
    [InlineData("192.168.1.5 [fd00::5]", "[fd00::5] is not")]
    [InlineData("192.168.1.5 fe80::1%12", "fe80::1%12 is not")]
    [InlineData("0.0.0.0", "cannot be a server")]
    [InlineData("192.168.1.5 ::", "cannot be a server")]
    public void Typing_mistakes_are_named(string text, string expected)
    {
        Assert.Null(DnsServers.Parse(text, out var problem));
        Assert.Contains(expected, problem);
    }

    // ─── Asking a server ────────────────────────────────────────────────────

    /// <summary>Answers one question on this PC with what <paramref name="reply"/> makes of it.</summary>
    private static async Task<TimeSpan?> AskFakeServerAsync(params Func<byte[], byte[]>[] replies)
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var asking = DnsProbe.AskAsync((IPEndPoint)server.Client.LocalEndPoint!, TimeSpan.FromSeconds(1));
        var question = await server.ReceiveAsync();
        foreach (var reply in replies)
        {
            await server.SendAsync(reply(question.Buffer), question.RemoteEndPoint);
        }
        return await asking;
    }

    private static byte[] Answer(byte[] question, byte flags = 0x80, byte answers = 1, byte idChange = 0)
    {
        var reply = question.ToArray();
        reply[0] ^= idChange;
        reply[2] |= 0x80;
        reply[3] = flags;
        reply[7] = answers;
        return reply;
    }

    [Fact]
    public async Task An_answer_counts() => Assert.NotNull(await AskFakeServerAsync(q => Answer(q)));

    [Fact]
    public async Task Refusals_empty_and_foreign_replies_do_not_count() => Assert.Null(await AskFakeServerAsync(
        q => Answer(q, flags: 0x85), q => Answer(q, answers: 0), q => Answer(q, idChange: 1), q => q, _ => [1, 2, 3]));

    [Fact]
    public async Task Bad_replies_do_not_hide_a_good_one() =>
        Assert.NotNull(await AskFakeServerAsync(q => Answer(q, idChange: 1), q => Answer(q)));

    [Fact]
    public async Task A_silent_server_gives_no_answer() => Assert.Null(await AskFakeServerAsync());

    // ─── Real Windows ───────────────────────────────────────────────────────

    [SystemFact]
    public void Servers_can_be_set_and_put_back()
    {
        var before = DnsServers.ConnectedAdapters();
        Assert.NotEmpty(before);
        foreach (var adapter in before)
        {
            DnsAdapter Now() => DnsServers.ConnectedAdapters().Single(a => a.Id == adapter.Id);
            try
            {
                DnsServers.Set(adapter, Quad9.Setting);
                Assert.Equal(Quad9, DnsServers.ProviderOf(Now()));
            }
            finally
            {
                DnsServers.Set(Now(), adapter.Setting);
            }
            Assert.Equal(adapter.Setting, Now().Setting);
        }
    }
}
