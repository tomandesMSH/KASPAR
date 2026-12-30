using System.Runtime.InteropServices;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Services;

/// <summary>What the This PC window shows. Only reads, and leaves out names of people and of the PC, so it can be shared.</summary>
internal static class PcInfo
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string Bios = @"HARDWARE\DESCRIPTION\System\BIOS";
    private const string Processor = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string SecureBoot = @"SYSTEM\CurrentControlSet\Control\SecureBoot\State";

    /// <summary>Labels with their text, in the order to show them. Anything Windows does not tell is left out.</summary>
    public static IReadOnlyList<(string Label, string Text)> Read(IRegistryReader registry)
    {
        var build = Environment.OSVersion.Version.Build;
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        (string Label, string? Text)[] all =
        [
            ("Windows", WindowsName(registry, build)),
            ("Build", WindowsBuild.Current(registry)),
            ("Installed", Read(registry, CurrentVersion, "InstallDate") is int seconds
                ? DateTimeOffset.FromUnixTimeSeconds((uint)seconds).LocalDateTime.ToString("yyyy-MM-dd")
                : null),
            ("Running for", FormatUptime(TimeSpan.FromMilliseconds(Environment.TickCount64))),
            ("Model", Join(Read(registry, Bios, "SystemManufacturer"), Read(registry, Bios, "SystemProductName"))),
            ("Processor", Join(Read(registry, Processor, "ProcessorNameString"))),
            ("Graphics", string.Join(", ", GraphicsCards())),
            ("Memory", DiskCleanup.FormatSize(memory)),
            ("Secure Boot", Read(registry, SecureBoot, "UEFISecureBootEnabled") switch
            {
                1 => "On",
                0 => "Off",
                _ => null,
            }),
        ];
        return all.Where(row => !string.IsNullOrEmpty(row.Text)).Select(row => (row.Label, row.Text!)).ToList();
    }

    /// <summary>For example "Windows 11 Pro 24H2".</summary>
    internal static string? WindowsName(IRegistryReader registry, int build)
    {
        var product = Read(registry, CurrentVersion, "ProductName") as string;
        // Windows 11 still calls itself Windows 10 here.
        if (build >= 22000)
        {
            product = product?.Replace("Windows 10", "Windows 11");
        }
        return Join(product, Read(registry, CurrentVersion, "DisplayVersion"));
    }

    internal static string FormatUptime(TimeSpan uptime)
    {
        static string Count(int number, string unit) => $"{number} {unit}{(number == 1 ? "" : "s")}";
        return uptime.Days > 0 ? $"{Count(uptime.Days, "day")} {Count(uptime.Hours, "hour")}"
            : uptime.Hours > 0 ? $"{Count(uptime.Hours, "hour")} {Count(uptime.Minutes, "minute")}"
            : Count(uptime.Minutes, "minute");
    }

    /// <summary>The report behind the Copy button, for bug reports.</summary>
    internal static string ToText(
        IEnumerable<(string Label, string Text)> rows, IEnumerable<string> drives, string version, IReadOnlyList<string> tweaksOn) =>
        string.Join(Environment.NewLine,
        [
            $"KASPAR: {version}",
            .. rows.Select(r => $"{r.Label}: {r.Text}"),
            .. drives,
            $"Tweaks on: {(tweaksOn.Count == 0 ? "none" : string.Join(", ", tweaksOn))}",
        ]);

    private static object? Read(IRegistryReader registry, string path, string name)
    {
        try
        {
            return registry.ReadValue(RegistryHive.LocalMachine, path, name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    /// <summary>The texts among the values, without the runs of spaces some manufacturers put in; null if there are none.</summary>
    private static string? Join(params object?[] values)
    {
        var words = values.OfType<string>().SelectMany(v => v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var text = string.Join(' ', words);
        return text.Length == 0 ? null : text;
    }

    /// <summary>The cards that drive a screen now; the registry would also list ones that were taken out.</summary>
    private static IEnumerable<string> GraphicsCards()
    {
        const int attached = 0x1; // DISPLAY_DEVICE_ATTACHED_TO_DESKTOP
        var names = new List<string>();
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & attached) != 0)
            {
                names.Add(device.Description.Trim());
            }
            device.Size = Marshal.SizeOf<DisplayDevice>();
        }
        return names.Distinct();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);
}
