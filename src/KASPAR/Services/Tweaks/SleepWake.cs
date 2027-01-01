using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace KASPAR.Services.Tweaks;

/// <summary>A program or driver that does not let the PC sleep at the moment.</summary>
/// <param name="Reason">In its own words; null if it gives none.</param>
internal sealed record SleepBlocker(string Name, bool KeepsScreenOn, string? Reason)
{
    public string Effect => KeepsScreenOn ? "Keeps the screen on, so the PC does not sleep either" : "Keeps the PC awake";
}

internal enum WakeKind
{
    Unknown,
    Device,
    Timer,
}

/// <summary>Something that woke the PC once or more.</summary>
/// <param name="Last">In local time.</param>
internal sealed record WakeCause(WakeKind Kind, string Title, int Count, DateTime Last)
{
    public string When => $"Woke the PC {CrashHistory.Times(Count)}, last on {Last.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
}

/// <summary>A device that Windows can allow to wake the PC, such as a mouse or a network card.</summary>
internal sealed record WakeDevice(string Name, bool CanWake);

/// <summary>Whether programs and scheduled tasks may wake the PC at a set time: 0 no, 1 yes, 2 only for important things.</summary>
internal readonly record struct WakeTimers(uint PluggedIn, uint OnBattery)
{
    public bool IsOn => PluggedIn != 0 || OnBattery != 0;
}

/// <summary>Finds out why a PC does not sleep or wakes up by itself, and changes what may wake it.</summary>
internal static partial class SleepWake
{
    // ─── What keeps the PC awake ────────────────────────────────────────────

    /// <summary>Only what does so right now. Needs administrator rights.</summary>
    public static IReadOnlyList<SleepBlocker> Blockers()
    {
        var (code, output) = SystemCommand.Read("powercfg.exe", "/requests", TimeSpan.FromMinutes(1));
        return code == 0
            ? ParseBlockers(output)
            : throw new InvalidOperationException($"Windows did not say what keeps the PC awake (error {code}).");
    }

    /// <summary>
    /// Goes by the order of the sections and the brackets, because the words can depend on the language of Windows:
    /// a line that ends with a colon starts a section, and one like "[PROCESS] \Device\...\player.exe" is an entry
    /// with its reason in the lines below.
    /// </summary>
    internal static IReadOnlyList<SleepBlocker> ParseBlockers(string output)
    {
        // The screen, the PC, and the PC with a dark screen. The sections after these do not stop it from sleeping.
        const int screen = 0, lastThatMatters = 2;
        var section = -1;
        var found = new List<(int Section, string Name, List<string> Reason)>();
        var inEntry = false;
        foreach (var line in output.Split('\n').Select(l => l.Trim()))
        {
            if (line.Length == 0)
            {
                inEntry = false;
            }
            else if (Entry().Match(line) is { Success: true } entry)
            {
                inEntry = true;
                found.Add((section, ShortName(entry.Groups[1].Value), []));
            }
            else if (inEntry)
            {
                found[^1].Reason.Add(line);
            }
            else if (line[^1] is ':' or '：')
            {
                section++;
            }
        }

        return found.Where(f => f.Section is >= screen and <= lastThatMatters)
            // A video player asks for both the screen and the PC.
            .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SleepBlocker(g.Key, g.Any(f => f.Section == screen),
                g.Select(f => string.Join(' ', f.Reason)).FirstOrDefault(r => r.Length > 0)))
            .ToList();
    }

    /// <summary>The file of a path, and a device without its long id.</summary>
    private static string ShortName(string name) =>
        name.StartsWith('\\') ? name[(name.LastIndexOf('\\') + 1)..] : DeviceId().Replace(name, "");

    [GeneratedRegex(@"^\[[^\]]+\]\s+(.+)$")]
    private static partial Regex Entry();

    [GeneratedRegex(@"\s+\([^()\s]+\\[^()]*\)$")]
    private static partial Regex DeviceId();

    // ─── What woke the PC ───────────────────────────────────────────────────

    private const string WakeProvider = "Microsoft-Windows-Power-Troubleshooter";

    /// <summary>The ones of the last <see cref="CrashHistory.Days"/> days, the most frequent first.</summary>
    public static IReadOnlyList<WakeCause> Causes() => Causes(CrashHistory.Query("System", CrashHistory.From(WakeProvider, 1)));

    internal static IReadOnlyList<WakeCause> Causes(IReadOnlyList<CrashHistory.LogEvent> wakes) => wakes
        // Windows also writes down a number for the kind of source, but Microsoft does not say what the numbers mean.
        .Select(e =>
        {
            var text = e["WakeSourceText"] is { Length: > 0 } source ? source : null;
            var owner = e["WakeTimerOwner"] is { Length: > 0 } program ? ShortName(program) : null;
            (WakeKind Kind, string Title) cause = (text, owner) switch
            {
                (null, null) => (WakeKind.Unknown, "Power button, lid or unknown"),
                (null, _) => (WakeKind.Timer, $"A timer of {owner}"),
                (not null, null) => (WakeKind.Device, text),
                _ => (WakeKind.Timer, text),
            };
            return (cause.Kind, cause.Title, e.Time);
        })
        .GroupBy(e => (e.Kind, e.Title))
        .Select(g => new WakeCause(g.Key.Kind, g.Key.Title, g.Count(), g.Max(e => e.Time).ToLocalTime()))
        .OrderByDescending(c => c.Count).ThenByDescending(c => c.Last).ToList();

    // ─── Devices ────────────────────────────────────────────────────────────

    private const uint DevicesPresent = 0x20000000;
    private const uint WakeEnabled = 0x08000000;
    private const uint WakeProgrammable = 0x04000000;

    /// <summary>The ones that can wake the PC from any kind of sleep.</summary>
    private const uint CanWakeFromSleep = 0x00F000F0;

    /// <summary>The devices Windows lets the user decide about, as in the Device Manager.</summary>
    public static IReadOnlyList<WakeDevice> Devices()
    {
        // Otherwise Windows collects all devices again for each question.
        var isOpen = DevicePowerOpen(0);
        try
        {
            var enabled = DeviceNames(WakeEnabled).ToHashSet();
            return DeviceNames(WakeProgrammable).Union(enabled)
                .Order(StringComparer.CurrentCultureIgnoreCase)
                .Select(name => new WakeDevice(name, enabled.Contains(name))).ToList();
        }
        finally
        {
            if (isOpen)
            {
                DevicePowerClose();
            }
        }
    }

    private static List<string> DeviceNames(uint filter)
    {
        var names = new List<string>();
        var buffer = new byte[2048];
        for (uint index = 0; ; index++)
        {
            var size = (uint)buffer.Length;
            if (!DevicePowerEnumDevices(index, DevicesPresent | filter, CanWakeFromSleep, buffer, ref size))
            {
                return names;
            }
            var name = Encoding.Unicode.GetString(buffer);
            names.Add(name[..name.IndexOf('\0')]);
        }
    }

    public static void SetDevice(string name, bool canWake)
    {
        const uint enable = 1, disable = 2;
        // Microsoft describes the result in two ways that contradict each other, so the device is asked instead.
        DevicePowerSetDeviceState(name, canWake ? enable : disable, IntPtr.Zero);
        if (Devices().FirstOrDefault(d => d.Name == name)?.CanWake != canWake)
        {
            throw new InvalidOperationException("Windows did not accept the change.");
        }
    }

    private const string SavedDevice = @"WakeDevice\", SavedTimers = @"WakeTimers\";

    /// <summary>Also remembers how it was before KASPAR.</summary>
    /// <param name="set">What changes it: <see cref="SetDevice(string, bool)"/>.</param>
    internal static void SetDevice(WakeDevice device, bool canWake, OriginalValueStore originals, Action<string, bool> set) =>
        SwitchMemory.Change(originals, SavedDevice + device.Name, device.Name, device.CanWake ? 1 : 0, canWake ? 1 : 0,
            () => set(device.Name, canWake));

    /// <summary>The devices that KASPAR turned on or off, that still are and that are still connected.</summary>
    internal static IReadOnlyList<WakeDevice> ChangedDevices(OriginalValueStore originals, Func<IReadOnlyList<WakeDevice>> list) =>
        originals.Ids(SavedDevice).Count == 0
            ? []
            : list().Where(d => originals.Find(SavedDevice + d.Name)?.Number is { } before && before != (d.CanWake ? 1 : 0)).ToList();

    // ─── Timers ─────────────────────────────────────────────────────────────

    private static Guid _sleepSettings = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static Guid _wakeTimers = new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d");
    private static Guid _balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");

    /// <summary>Those of the active power plan.</summary>
    public static WakeTimers Timers() => Timers(PowerPlanManager.GetActiveScheme());

    internal static WakeTimers Timers(Guid plan)
    {
        Check(PowerReadACValueIndex(IntPtr.Zero, ref plan, ref _sleepSettings, ref _wakeTimers, out var pluggedIn));
        Check(PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref _sleepSettings, ref _wakeTimers, out var onBattery));
        return new WakeTimers(pluggedIn, onBattery);
    }

    /// <summary>Turning them on goes back to the defaults of Windows.</summary>
    public static void SetTimers(bool on) => SetTimers(
        PowerPlanManager.GetActiveScheme(), on ? DefaultTimers() : default, OriginalValueStore.Default, Timers, SetTimers);

    /// <summary>Also remembers how they were before KASPAR. Each power plan has its own.</summary>
    internal static void SetTimers(
        Guid plan, WakeTimers timers, OriginalValueStore originals, Func<Guid, WakeTimers> read, Action<Guid, WakeTimers> write) =>
        SwitchMemory.Change(originals, SavedTimers + plan, "Timers", ToNumber(read(plan)), ToNumber(timers), () => write(plan, timers));

    /// <summary>The power plans whose timers KASPAR changed and that still are, with how they were.</summary>
    internal static IReadOnlyList<(PowerPlanInfo Plan, WakeTimers Before)> ChangedTimers(
        OriginalValueStore originals, Func<IReadOnlyList<PowerPlanInfo>> plans, Func<Guid, WakeTimers> read)
    {
        var saved = SwitchMemory.Find(originals, SavedTimers);
        return saved.Count == 0
            ? []
            : plans().Join(saved, p => p.Guid.ToString(), s => s.Key, (p, s) => (Plan: p, s.Before))
                .Where(c => ToNumber(read(c.Plan.Guid)) != c.Before)
                .Select(c => (c.Plan, new WakeTimers((uint)c.Before >> 8, (uint)c.Before & 0xFF)))
                .ToList();
    }

    private static int ToNumber(WakeTimers timers) => (int)(timers.PluggedIn << 8 | timers.OnBattery & 0xFF);

    internal static void SetTimers(WakeTimers timers) => SetTimers(PowerPlanManager.GetActiveScheme(), timers);

    internal static void SetTimers(Guid plan, WakeTimers timers)
    {
        Check(PowerWriteACValueIndex(IntPtr.Zero, ref plan, ref _sleepSettings, ref _wakeTimers, timers.PluggedIn));
        Check(PowerWriteDCValueIndex(IntPtr.Zero, ref plan, ref _sleepSettings, ref _wakeTimers, timers.OnBattery));
        // Windows only uses changes to the active plan once it is made active again.
        if (plan == PowerPlanManager.GetActiveScheme())
        {
            PowerPlanManager.Activate(plan);
        }
        if (Timers(plan) != timers)
        {
            throw new InvalidOperationException("Windows did not accept the change. A policy may decide about it.");
        }
    }

    private static WakeTimers DefaultTimers()
    {
        var timers = PowerReadACDefaultIndex(IntPtr.Zero, ref _balanced, ref _sleepSettings, ref _wakeTimers, out var pluggedIn) == 0
            && PowerReadDCDefaultIndex(IntPtr.Zero, ref _balanced, ref _sleepSettings, ref _wakeTimers, out var onBattery) == 0
            ? new WakeTimers(pluggedIn, onBattery) : default;
        return timers.IsOn ? timers : new WakeTimers(1, 0);
    }

    private static void Check(uint status)
    {
        if (status != 0)
        {
            throw new InvalidOperationException(status == 5
                ? "Access denied - run KASPAR as administrator."
                : $"Windows could not read or change the wake timers (error {status}).");
        }
    }

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool DevicePowerOpen(uint debugMask);

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool DevicePowerClose();

    [DllImport("powrprof.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool DevicePowerEnumDevices(uint index, uint interpretation, uint query, [Out] byte[] buffer, ref uint size);

    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)]
    private static extern uint DevicePowerSetDeviceState(string name, uint flags, IntPtr data);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid plan, ref Guid group, ref Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACDefaultIndex(IntPtr root, ref Guid personality, ref Guid group, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCDefaultIndex(IntPtr root, ref Guid personality, ref Guid group, ref Guid setting, out uint value);
}
