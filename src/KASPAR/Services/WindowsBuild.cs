using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Services;

internal static class WindowsBuild
{
    /// <summary>Build with its update revision, e.g. "26100.4061"; monthly updates only change the revision.</summary>
    public static string Current(IRegistryReader reader)
    {
        var build = Environment.OSVersion.Version.Build;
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
