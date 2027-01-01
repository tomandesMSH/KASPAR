using System.Net;
using System.Net.Sockets;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

[Collection(ChangesWindows.Name)]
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

    [Fact]
    public void What_was_there_before_the_first_change_can_be_brought_back()
    {
        Assert.Null(DnsServers.Before(Adapter(DnsSetting.Automatic), Store()));
        Assert.False(DnsServers.HasBefore(Store()));

        Set(Adapter(DnsSetting.Automatic), Quad9.Setting);
        Set(Adapter(Quad9.Setting), DnsServers.Providers[0].Setting);
        Assert.True(DnsServers.HasBefore(Store()));
        Assert.Equal(DnsSetting.Automatic, DnsServers.Before(Adapter(DnsServers.Providers[0].Setting), Store()));
        // Changed in Windows since, so it is the user's own choice.
        Assert.Null(DnsServers.Before(Adapter(new DnsSetting("192.168.1.5", "")), Store()));

        Set(Adapter(DnsServers.Providers[0].Setting), DnsSetting.Automatic);
        Assert.False(DnsServers.HasBefore(Store()));
    }

    [Fact]
    public void IPv6_servers_of_an_adapter_without_IPv6_do_not_matter()
    {
        var own = new DnsSetting("192.168.1.5", "");
        Set(Adapter(own, hasIpv6: false), Quad9.Setting);
        Assert.Equal(own, DnsServers.Before(Adapter(Quad9.Setting with { Ipv6 = "" }, hasIpv6: false), Store()));
    }

    [Fact]
    public void A_change_that_fails_halfway_is_taken_back()
    {
        var own = new DnsSetting("192.168.1.5", "");
        Set(Adapter(own), Quad9.Setting);
        _written.Clear();

        Assert.Throws<InvalidOperationException>(() => DnsServers.Set(Adapter(Quad9.Setting), DnsServers.Providers[0].Setting,
            (_, ipv6, servers) =>
            {
                if (servers == DnsServers.Providers[0].Setting.Ipv6) throw new InvalidOperationException("refused");
                _written.Add((ipv6, servers));
            }, Store()));

        Assert.Equal([(false, "1.1.1.1,1.0.0.1"), (false, Quad9.Setting.Ipv4), (true, Quad9.Setting.Ipv6)], _written);
        // Still known, because the adapter uses the servers of the first change again.
        Assert.Equal(own, DnsServers.Before(Adapter(Quad9.Setting), Store()));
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

    // ─── Encryption ─────────────────────────────────────────────────────────

    [Fact]
    public void Encryption_counts_only_if_every_address_has_it()
    {
        // Windows may write the same IPv6 address in another way.
        var all = DnsEncryption.ReadAddresses("9.9.9.9\r\n149.112.112.112\r\n2620:FE:0:0::FE\r\n2620:fe::9\r\n\r\nnoise");
        Assert.Equal(4, all.Count);
        Assert.True(DnsEncryption.IsOn(Quad9, all));
        Assert.False(DnsEncryption.IsOn(Quad9, all.Where(a => a.ToString() != "2620:fe::9").ToHashSet()));
        Assert.False(DnsEncryption.IsOn(DnsServers.Providers[0], all));
    }

    [Fact]
    public void Turning_encryption_on_adds_unknown_servers_and_turning_it_off_does_not()
    {
        var on = DnsEncryption.SetArguments(Quad9, on: true);
        Assert.Contains("'9.9.9.9','149.112.112.112','2620:fe::fe','2620:fe::9'", on);
        Assert.Contains("DohTemplate = 'https://dns.quad9.net/dns-query'; AllowFallbackToUdp = $true; AutoUpgrade = $true", on);
        Assert.Contains("Add-DnsClientDohServerAddress", on);

        var off = DnsEncryption.SetArguments(Quad9, on: false);
        Assert.Contains("AllowFallbackToUdp = $false; AutoUpgrade = $false", off);
        Assert.DoesNotContain("Add-DnsClientDohServerAddress", off);
    }

    /// <summary>The script stands in quotes on the command line, so one more of them would cut it short.</summary>
    [Fact]
    public void Encryption_scripts_are_quoted_and_closed() => Assert.All(DnsServers.Providers, p =>
    {
        Assert.Matches(@"^https://[a-z0-9.-]+/dns-query$", p.EncryptedUrl);
        foreach (var on in new[] { true, false })
        {
            var script = DnsEncryption.SetArguments(p, on);
            Assert.Equal(2, script.Count(c => c == '"'));
            Assert.EndsWith("\"", script);
            Assert.Equal(script.Count(c => c == '{'), script.Count(c => c == '}'));
        }
    });

    [Fact]
    public void A_failing_encryption_change_is_an_error() =>
        Assert.Contains("Quad9", Assert.Throws<InvalidOperationException>(() => DnsEncryption.Set(Quad9, true, (_, _) => 1)).Message);

    [Fact]
    public void Only_the_prohibiting_policy_forbids_encryption()
    {
        void Policy(int value) =>
            _registry.Values[(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "DoHPolicy")] = value;
        Assert.False(DnsEncryption.IsProhibited(_registry));
        Policy(2);
        Assert.False(DnsEncryption.IsProhibited(_registry));
        Policy(1);
        Assert.True(DnsEncryption.IsProhibited(_registry));
    }

    [Fact]
    public async Task A_server_without_HTTPS_does_not_count_as_encrypted()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var asking = DnsProbe.AskEncryptedAsync(new Uri(Quad9.EncryptedUrl), (IPEndPoint)server.LocalEndpoint, TimeSpan.FromSeconds(5));
        using (var client = await server.AcceptTcpClientAsync())
        {
            await client.GetStream().WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
        }
        Assert.False(await asking);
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

    /// <summary>
    /// Proves that Windows really asks over HTTPS: without the fallback, names are found with the right web address and
    /// not with a wrong one. AdGuard, because Windows does not know its servers from the start.
    /// </summary>
    [SystemFact]
    public void Windows_asks_encrypted_when_it_is_turned_on()
    {
        const string powerShell = @"WindowsPowerShell\v1.0\powershell.exe";
        var adGuard = DnsServers.Providers.Single(p => p.Name == "AdGuard");
        void Require(string url) => Assert.Equal(0, SystemCommand.Run(powerShell,
            "-NoProfile -NonInteractive -Command \"$ErrorActionPreference = 'Stop'; "
            + $"'{string.Join("','", adGuard.Ipv4.Concat(adGuard.Ipv6))}' | ForEach-Object {{ Set-DnsClientDohServerAddress "
            + $"-ServerAddress $_ -DohTemplate '{url}' -AllowFallbackToUdp $false -AutoUpgrade $true }}\"", TimeSpan.FromMinutes(1)));
        static bool CanLookUp()
        {
            DnsServers.ForgetAnswers();
            try
            {
                return Dns.GetHostAddresses("example.com").Length > 0;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        var before = DnsServers.ConnectedAdapters();
        try
        {
            DnsEncryption.Set(adGuard, on: true);
            Assert.True(DnsEncryption.IsOn(adGuard, DnsEncryption.EncryptedServers()));
            foreach (var adapter in before)
            {
                DnsServers.Set(adapter, adGuard.Setting);
            }

            Require(adGuard.EncryptedUrl);
            Assert.True(CanLookUp());
            Require("https://dns.adguard-dns.com/kaspar-wrong-address");
            Assert.False(CanLookUp());

            DnsEncryption.Set(adGuard, on: false);
            Assert.False(DnsEncryption.IsOn(adGuard, DnsEncryption.EncryptedServers()));
            Assert.True(CanLookUp());
        }
        finally
        {
            DnsEncryption.Set(adGuard, on: false);
            foreach (var adapter in DnsServers.ConnectedAdapters())
            {
                if (before.FirstOrDefault(b => b.Id == adapter.Id) is { } earlier)
                {
                    DnsServers.Set(adapter, earlier.Setting);
                }
            }
        }
    }

    [SystemFact]
    public async Task Providers_answer_encrypted()
    {
        foreach (var provider in DnsServers.Providers)
        {
            Assert.True(await DnsProbe.AnswersEncryptedAsync(provider.EncryptedUrl, provider.Ipv4), provider.Name);
        }
    }
}
