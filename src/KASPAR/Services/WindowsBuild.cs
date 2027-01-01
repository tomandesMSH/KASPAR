using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Services;

internal static class WindowsBuild
{
    // The first builds of the versions that brought a setting some tweak changes.
    public const int Windows10Version20H2 = 19042;
    public const int WindowsServer2022 = 20348;
    public const int Windows11 = 22000;
    public const int Windows11Version22H2 = 22621;
    public const int Windows11Version24H2 = 26100;

    public static int Number => Environment.OSVersion.Version.Build;

    /// <summary>One of the versions above in words, for example "Windows 11 22H2".</summary>
    public static string NameOf(int build) => build switch
    {
        Windows10Version20H2 => "Windows 10 20H2",
        WindowsServer2022 => "Windows Server 2022",
        Windows11 => "Windows 11",
        Windows11Version22H2 => "Windows 11 22H2",
        Windows11Version24H2 => "Windows 11 24H2",
        _ => $"Windows build {build}",
    };

    /// <summary>Build with its update revision, e.g. "26100.4061"; monthly updates only change the revision.</summary>
    public static string Current(IRegistryReader reader)
    {
        var build = Number;
        try
        {
            return reader.ReadValue(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "UBR") is int revision
                ? $"{build}.{revision}"
                : $"{build}";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return $"{build}";
        }
    }
}
