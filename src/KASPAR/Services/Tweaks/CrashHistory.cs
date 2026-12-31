using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace KASPAR.Services.Tweaks;

/// <summary>Something that went wrong once or more.</summary>
/// <param name="Last">In local time.</param>
/// <param name="Advice">What it may come from and what may help; null if there is nothing to say.</param>
internal sealed record CrashEntry(string Title, string Happened, DateTime Last, string? Advice)
{
    public string When => $"{Happened}, last on {Last.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
}

/// <param name="Windows">Blue screens and PCs that went off without shutting down.</param>
/// <param name="Hardware">Errors of drives, the graphics card and the like that did not have to stop Windows.</param>
/// <param name="Programs">The ones with the most crashes first.</param>
/// <param name="IsCut">There were so many events that older ones were not read.</param>
internal sealed record CrashReport(
    IReadOnlyList<CrashEntry> Windows, IReadOnlyList<CrashEntry> Hardware, IReadOnlyList<CrashEntry> Programs, bool IsCut)
{
    public bool IsEmpty => Windows.Count + Hardware.Count + Programs.Count == 0;
}

/// <summary>Finds crashes in the event log, where Windows writes them down but hardly anyone looks. Changes nothing.</summary>
internal static partial class CrashHistory
{
    public const int Days = 30;
    internal const int MaxEvents = 1000;

    private const string PowerProvider = "Microsoft-Windows-Kernel-Power";
    private const string BlueScreenProvider = "Microsoft-Windows-WER-SystemErrorReporting";
    private const string HardwareProvider = "Microsoft-Windows-WHEA-Logger";
    private const string ProgramCrash = "Application Error";
    private const string ProgramHang = "Application Hang";

    /// <summary>One entry of the event log. Its data does not depend on the language of Windows, unlike the message.</summary>
    internal sealed record LogEvent(string Provider, int Id, DateTime Time, IReadOnlyList<(string? Name, string Value)> Data)
    {
        public string? this[string name] => Data.FirstOrDefault(d => d.Name == name).Value;

        /// <summary>For the events whose data has no names on older versions of Windows.</summary>
        public string? this[int index] => index < Data.Count && Data[index].Value.Length > 0 ? Data[index].Value : null;
    }

    /// <summary>Takes a few seconds.</summary>
    public static CrashReport Read()
    {
        // Three questions, so that thousands of events of one kind cannot push the blue screens out.
        var windows = Query("System", $"{From(PowerProvider, 41)} or {From(BlueScreenProvider, 1001)}");
        var hardware = Query("System",
            // Level 3 are errors the hardware corrected by itself, which some healthy PCs report all the time.
            $"(Provider[@Name='{HardwareProvider}'] and (Level=1 or Level=2)) or {From("disk", 7)} or {From("Ntfs", 55)} "
            + $"or {From("Microsoft-Windows-Ntfs", 55)} or {From("Display", 4101)}");
        var programs = Query("Application", $"{From(ProgramCrash, 1000)} or {From(ProgramHang, 1002)}");
        return Report(windows, hardware, programs);
    }

    internal static string From(string provider, int id) => $"(Provider[@Name='{provider}'] and EventID={id})";

    /// <summary>The events of the last <see cref="Days"/> days that fit, newest first.</summary>
    internal static IReadOnlyList<LogEvent> Query(string log, string condition)
    {
        var milliseconds = (long)TimeSpan.FromDays(Days).TotalMilliseconds;
        // Without /uni, names with letters the console does not know would be damaged.
        var (code, output) = SystemCommand.Read("wevtutil.exe",
            $"qe {log} \"/q:*[System[TimeCreated[timediff(@SystemTime) <= {milliseconds}] and ({condition})]]\" "
            + $"/f:xml /e:Events /rd:true /c:{MaxEvents} /uni:true", TimeSpan.FromMinutes(2), Encoding.Unicode);
        return code == 0
            ? Parse(output)
            : throw new InvalidOperationException($"The event log of Windows could not be read (error {code}).");
    }

    internal static IReadOnlyList<LogEvent> Parse(string xml)
    {
        try
        {
            // Programs can write characters into the log that are not allowed in XML.
            using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), new XmlReaderSettings { CheckCharacters = false });
            return XDocument.Load(reader).Root!.Elements().Select(ToEvent).OfType<LogEvent>().ToList();
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException("The event log of Windows gave an answer that KASPAR does not understand.", ex);
        }
    }

    private static LogEvent? ToEvent(XElement element)
    {
        var space = element.Name.Namespace;
        var system = element.Element(space + "System");
        if (system?.Element(space + "Provider")?.Attribute("Name")?.Value is not { } provider
            || !int.TryParse(system.Element(space + "EventID")?.Value, CultureInfo.InvariantCulture, out var id)
            || !DateTime.TryParse(system.Element(space + "TimeCreated")?.Attribute("SystemTime")?.Value,
                CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time))
        {
            return null;
        }
        var data = element.Element(space + "EventData")?.Elements(space + "Data")
            .Select(d => (d.Attribute("Name")?.Value, d.Value.Trim())).ToList();
        return new LogEvent(provider, id, time, data ?? []);
    }

    internal static CrashReport Report(
        IReadOnlyList<LogEvent> windows, IReadOnlyList<LogEvent> hardware, IReadOnlyList<LogEvent> programs) =>
        new(WindowsCrashes(windows), HardwareErrors(hardware), ProgramCrashes(programs),
            new[] { windows, hardware, programs }.Any(e => e.Count >= MaxEvents));

    // ─── Windows ────────────────────────────────────────────────────────────

    private static List<CrashEntry> WindowsCrashes(IReadOnlyList<LogEvent> events)
    {
        var crashes = new List<(DateTime Time, long Code, bool PowerButton)>();
        var blueScreens = events.Where(e => e.Provider == BlueScreenProvider).ToList();
        crashes.AddRange(blueScreens.Select(e => (e.Time, BlueScreenCode(e), false)));

        // At the next start Windows writes that it was not shut down, after a blue screen as well. That is one crash, not two.
        foreach (var start in events.Where(e => e.Provider == PowerProvider).OrderBy(e => e.Time))
        {
            _ = long.TryParse(start["BugcheckCode"], CultureInfo.InvariantCulture, out var code);
            var same = blueScreens
                .Where(b => (b.Time - start.Time).Duration() < TimeSpan.FromMinutes(10) && (code == 0 || code == BlueScreenCode(b)))
                .MinBy(b => (b.Time - start.Time).Duration());
            if (same is not null)
            {
                blueScreens.Remove(same);
                continue;
            }
            var button = start["LongPowerButtonPressDetected"] == "true"
                || (start["PowerButtonTimestamp"] is { Length: > 0 } pressed && pressed != "0");
            crashes.Add((start.Time, code, button));
        }

        return crashes
            // Newer versions of Windows also have a code of their own for the held power button.
            .GroupBy(c => c.Code == HeldPowerButton || (c.Code == 0 && c.PowerButton) ? (Code: 0L, PowerButton: true) : (c.Code, false))
            .Select(g =>
            {
                var (title, advice) = g.Key switch
                {
                    (0, true) => ("Turned off with the power button",
                        "Somebody held the button down, probably because the PC no longer reacted."),
                    (0, false) => ("Went off or froze without a blue screen",
                        "A power cut, an empty battery, overheating or a weak power supply. Check the cables and whether the fans turn."),
                    var (code, _) => BlueScreen(code),
                };
                return new CrashEntry(title, Times(g.Count()), Local(g.Max(c => c.Time)), advice);
            })
            .OrderByDescending(e => e.Last).ToList();
    }

    /// <summary>The first part of, for example, "0x0000009f (0x0000000000000003, 0xffffe001, ...)".</summary>
    private static long BlueScreenCode(LogEvent e) =>
        FirstHexNumber().Match(e["param1"] ?? e[0] ?? "") is { Success: true } match
        && long.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) ? code : -1;

    private const long HeldPowerButton = 0x1C8;

    private const string Driver = "Usually a driver. Update the drivers of the graphics card, network and mainboard, "
        + "and unplug or remove what you added last.";
    private const string Memory = "Often faulty memory, sometimes a driver. Search for Windows Memory Diagnostic in Start and run it.";
    private const string Drive = "Often the drive. Back up your files and look at it in Drives & BitLocker.";
    private const string Graphics = "Usually the graphics driver. Install the newest one, and check whether the graphics card gets too hot.";
    private const string Hardware = "Usually hardware that is faulty, too hot or overclocked. Undo overclocking and check the cooling.";
    private const string SystemFiles = "Often damaged Windows files. Run \"Windows files are damaged\" in Fix Problems.";

    private static (string Title, string? Advice) BlueScreen(long code)
    {
        // The names are the ones of Microsoft, and what most help on the internet is listed under.
        (string? Name, string? Advice) known = code switch
        {
            0x0A => ("IRQL_NOT_LESS_OR_EQUAL", Driver),
            0x19 => ("BAD_POOL_HEADER", Driver),
            0x1A => ("MEMORY_MANAGEMENT", Memory),
            0x1E => ("KMODE_EXCEPTION_NOT_HANDLED", Driver),
            0x24 => ("NTFS_FILE_SYSTEM", Drive),
            0x3B => ("SYSTEM_SERVICE_EXCEPTION", Driver),
            0x4E => ("PFN_LIST_CORRUPT", Memory),
            0x50 => ("PAGE_FAULT_IN_NONPAGED_AREA", Memory),
            0x77 => ("KERNEL_STACK_INPAGE_ERROR", Drive),
            0x7A => ("KERNEL_DATA_INPAGE_ERROR", Drive),
            0x7B => ("INACCESSIBLE_BOOT_DEVICE", Drive),
            0x7E => ("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", Driver),
            0x7F => ("UNEXPECTED_KERNEL_MODE_TRAP", Memory),
            0x9F => ("DRIVER_POWER_STATE_FAILURE", Driver),
            0xC2 => ("BAD_POOL_CALLER", Driver),
            0xC5 => ("DRIVER_CORRUPTED_EXPOOL", Driver),
            0xD1 => ("DRIVER_IRQL_NOT_LESS_OR_EQUAL", Driver),
            0xE2 => ("MANUALLY_INITIATED_CRASH", "Somebody started it on purpose, for a test."),
            0xEF => ("CRITICAL_PROCESS_DIED", SystemFiles),
            0xF4 => ("CRITICAL_OBJECT_TERMINATION", Drive),
            0xF7 => ("DRIVER_OVERRAN_STACK_BUFFER", Driver),
            0x101 => ("CLOCK_WATCHDOG_TIMEOUT", Hardware),
            0x109 => ("CRITICAL_STRUCTURE_CORRUPTION", Memory),
            0x116 => ("VIDEO_TDR_FAILURE", Graphics),
            0x119 => ("VIDEO_SCHEDULER_INTERNAL_ERROR", Graphics),
            0x124 => ("WHEA_UNCORRECTABLE_ERROR", Hardware),
            0x133 => ("DPC_WATCHDOG_VIOLATION", Driver),
            0x139 => ("KERNEL_SECURITY_CHECK_FAILURE", Driver),
            0x13A => ("KERNEL_MODE_HEAP_CORRUPTION", Driver),
            0x154 => ("UNEXPECTED_STORE_EXCEPTION", Drive),
            0xC000021A => ("WINLOGON_FATAL_ERROR", SystemFiles),
            _ => (null, null),
        };
        return code < 0 ? ("Blue screen", null)
            : known.Name is null ? ($"Blue screen 0x{code:X}", "Search the internet for this code together with the word bugcheck.")
            : ($"Blue screen {known.Name} (0x{code:X})", known.Advice);
    }

    // ─── Hardware ───────────────────────────────────────────────────────────

    private static List<CrashEntry> HardwareErrors(IReadOnlyList<LogEvent> events) => events
        .GroupBy(e => e.Provider switch
        {
            HardwareProvider => ("The hardware reported an error", Hardware),
            // The number is the one Disk Management shows.
            "disk" => (DriveNumber().Match(e[0] ?? "") is { Success: true } number
                ? $"Drive {number.Groups[1].Value} has a bad block" : "A drive has a bad block", Drive),
            "Display" => (e[0] is { } driver ? $"The graphics driver {driver} stopped for a moment" : "The graphics driver stopped for a moment", Graphics),
            _ => (e["DriveName"] is { Length: > 0 } drive ? $"The file system of {drive} is damaged" : "The file system of a drive is damaged",
                "Back up your files. Then open the properties of the drive in File Explorer, and there Tools and Check."),
        })
        .Select(g => new CrashEntry(g.Key.Item1, Times(g.Count()), Local(g.Max(e => e.Time)), g.Key.Item2))
        .OrderByDescending(e => e.Last).ToList();

    // ─── Programs ───────────────────────────────────────────────────────────

    private static List<CrashEntry> ProgramCrashes(IReadOnlyList<LogEvent> events) => events
        .Where(e => e[0] is not null)
        .GroupBy(e => e[0]!, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(e => e.Time))
        .Select(g =>
        {
            var crashes = g.Where(e => e.Provider == ProgramCrash).ToList();
            var hangs = g.Count() - crashes.Count;
            var happened = (crashes.Count, hangs) switch
            {
                (0, _) => $"Stopped responding {Times(hangs)}",
                (_, 0) => $"Crashed {Times(crashes.Count)}",
                _ => $"Crashed {Times(crashes.Count)} and stopped responding {Times(hangs)}",
            };
            // The file it happened in can belong to something else, such as an overlay or a graphics driver.
            var file = crashes.Select(e => e[3]).OfType<string>()
                .Where(f => !f.Equals(g.Key, StringComparison.OrdinalIgnoreCase) && !f.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => f, StringComparer.OrdinalIgnoreCase).MaxBy(f => f.Count());
            return new CrashEntry(g.Key, happened, Local(g.Max(e => e.Time)), file is null ? null
                : file.Count() == crashes.Count ? $"In the file {file.Key}" : $"{Times(file.Count())} in the file {file.Key}");
        }).ToList();

    // ─── Text ───────────────────────────────────────────────────────────────

    /// <summary>To ask somebody for help with. Contains no folders, because they often have the name of the user in them.</summary>
    internal static string ToText(CrashReport report, DateTime now)
    {
        var text = new StringBuilder().AppendLine(
            $"Crashes of the last {Days} days, {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        foreach (var (name, entries) in new[] { ("Windows", report.Windows), ("Hardware", report.Hardware), ("Programs", report.Programs) })
        {
            text.AppendLine().AppendLine(name);
            foreach (var entry in entries)
            {
                text.AppendLine($"- {entry.Title}: {entry.When}{(name == "Programs" && entry.Advice is { } file ? $". {file}" : "")}");
            }
            if (entries.Count == 0)
            {
                text.AppendLine("- nothing recorded");
            }
        }
        if (report.IsCut)
        {
            text.AppendLine().AppendLine(CutNote);
        }
        return text.ToString();
    }

    internal static readonly string CutNote =
        $"There are more than {MaxEvents.ToString("N0", CultureInfo.InvariantCulture)} events of one kind. Older ones are not counted.";

    internal static string Times(int count) => count == 1 ? "once" : $"{count} times";

    private static DateTime Local(DateTime utc) => utc.ToLocalTime();

    [GeneratedRegex("^0x([0-9a-fA-F]{1,8})")]
    private static partial Regex FirstHexNumber();

    [GeneratedRegex("Harddisk([0-9]+)")]
    private static partial Regex DriveNumber();
}
