using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>A line of the hosts file that is in use.</summary>
/// <param name="Text">The whole line as it is in the file.</param>
internal sealed record HostsLine(string Text, IPAddress Address, IReadOnlyList<string> Names)
{
    /// <summary>The names lead nowhere. Ad blockers do this, and so do viruses with the addresses of updates.</summary>
    public bool Blocks => IPAddress.IsLoopback(Address) || Address.Equals(IPAddress.Any) || Address.Equals(IPAddress.IPv6Any)
        || Address.Equals(IPAddress.Broadcast);

    /// <summary>The names lead to a device in the own network, such as a NAS.</summary>
    public bool IsLocal
    {
        get
        {
            var address = Address.IsIPv4MappedToIPv6 ? Address.MapToIPv4() : Address;
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
            }
            return address.GetAddressBytes() is [10, ..] or [172, >= 16 and < 32, ..] or [192, 168, ..] or [169, 254, ..];
        }
    }
}

/// <summary>The file in which Windows looks up the address of a name before it asks a DNS server.</summary>
internal static class HostsFile
{
    private const string Mark = "# Turned off by KASPAR: ";

    // Keeps every byte as it is, whatever the encoding of the comments in the file.
    private static readonly Encoding Bytes = Encoding.Latin1;

    /// <summary>Windows can be told to use another folder, and so can a virus.</summary>
    public static string PathOf(IRegistryReader registry) => Path.Combine(
        registry.ReadValue(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters", "DataBasePath") is string { Length: > 0 } folder
            ? Environment.ExpandEnvironmentVariables(folder)
            : Path.Combine(Environment.SystemDirectory, "drivers", "etc"),
        "hosts");

    public static IReadOnlyList<HostsLine> Read(string path) => File.Exists(path) ? Parse(Load(path)) : [];

    /// <summary>Not with ReadAllText, which drops the mark at the start of a file.</summary>
    private static string Load(string path) => Bytes.GetString(File.ReadAllBytes(path));

    internal static IReadOnlyList<HostsLine> Parse(string text) =>
        text.Split('\n').Select(ParseLine).OfType<HostsLine>().ToList();

    private static HostsLine? ParseLine(string line)
    {
        line = line.TrimEnd('\r');
        var words = line.Split('#')[0].Replace("\u00EF\u00BB\u00BF", "") // the mark some editors put at the start of a file
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 && IPAddress.TryParse(words[0], out var address) ? new HostsLine(line, address, words[1..]) : null;
    }

    /// <summary>Turns lines into comments, so they can be brought back by hand. The rest of the file stays as it is.</summary>
    public static void TurnOff(string path, IEnumerable<HostsLine> lines)
    {
        var old = Load(path);
        var text = AsComments(old, lines);
        if (text == old)
        {
            return;
        }
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
        try
        {
            File.WriteAllBytes(path, Bytes.GetBytes(text));
        }
        finally
        {
            File.SetAttributes(path, attributes);
        }
    }

    internal static string AsComments(string text, IEnumerable<HostsLine> lines)
    {
        var off = lines.Select(l => l.Text).ToHashSet();
        return string.Join('\n', text.Split('\n').Select(line => off.Contains(line.TrimEnd('\r')) ? Mark + line : line));
    }
}
