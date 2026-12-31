using System.Net;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// Makes Windows look up names over HTTPS (DoH), so the network in between cannot read or change them. Windows keeps this
/// for each server address, whatever adapter uses it, and only does it for servers whose web address it knows.
/// </summary>
internal static class DnsEncryption
{
    private const string PowerShell = @"WindowsPowerShell\v1.0\powershell.exe";
    // Named with its folder, because KASPAR started from PowerShell 7 would look for modules in other places first.
    private const string Start = @"-NoProfile -NonInteractive -Command ""$ErrorActionPreference = 'Stop'; Import-Module $PSHOME\Modules\DnsClient; ";

    /// <summary>Windows 10 cannot do it.</summary>
    public static bool IsSupported => WindowsBuild.Number >= WindowsBuild.WindowsServer2022;

    /// <summary>The policy "Configure DNS over HTTPS (DoH) name resolution", set to prohibit it.</summary>
    public static bool IsProhibited(IRegistryReader registry) =>
        registry.ReadValue(RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "DoHPolicy") is 1;

    /// <summary>The servers Windows asks encrypted. Takes a second or two, because PowerShell has to start.</summary>
    public static IReadOnlySet<IPAddress> EncryptedServers()
    {
        var (code, output) = SystemCommand.Read(PowerShell,
            Start + "Get-DnsClientDohServerAddress | Where-Object AutoUpgrade | ForEach-Object ServerAddress\"", TimeSpan.FromMinutes(1));
        return code == 0
            ? ReadAddresses(output)
            : throw new InvalidOperationException($"Windows did not say which servers are asked encrypted (code {code}).");
    }

    internal static IReadOnlySet<IPAddress> ReadAddresses(string output) => output
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(line => IPAddress.TryParse(line, out var address) ? address : null)
        .OfType<IPAddress>()
        .ToHashSet();

    /// <summary>True only if it is so for every address, because Windows may ask any of them.</summary>
    public static bool IsOn(DnsProvider provider, IReadOnlySet<IPAddress> encrypted) =>
        provider.Ipv4.Concat(provider.Ipv6).All(a => encrypted.Contains(IPAddress.Parse(a)));

    public static void Set(DnsProvider provider, bool on) =>
        Set(provider, on, (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(1)));

    internal static void Set(DnsProvider provider, bool on, PcBackup.Runner run)
    {
        var code = run(PowerShell, SetArguments(provider, on));
        if (code != 0)
        {
            throw new InvalidOperationException($"Windows did not change the encryption for {provider.Name} (code {code}).");
        }
    }

    /// <summary>
    /// Always names all values, because the cmdlet resets the ones left out. Falling back to normal lookups stays allowed:
    /// the login pages of hotels and trains need them, and without it a PC there would have no internet at all.
    /// </summary>
    internal static string SetArguments(DnsProvider provider, bool on)
    {
        var addresses = string.Join(",", provider.Ipv4.Concat(provider.Ipv6).Select(a => $"'{a}'"));
        var value = on ? "$true" : "$false";
        // Windows only knows some of the providers from the start.
        var otherwise = on ? "else { Add-DnsClientDohServerAddress @wanted } " : "";
        return Start
            + "$known = @(Get-DnsClientDohServerAddress | ForEach-Object ServerAddress); "
            + $"foreach ($address in {addresses}) {{ "
            + $"$wanted = @{{ ServerAddress = $address; DohTemplate = '{provider.EncryptedUrl}'; AllowFallbackToUdp = {value}; AutoUpgrade = {value} }}; "
            + $"if ($known -contains $address) {{ Set-DnsClientDohServerAddress @wanted }} {otherwise}}}\"";
    }
}
