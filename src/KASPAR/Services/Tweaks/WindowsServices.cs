using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>A service of Windows, or several that only make sense together.</summary>
/// <param name="Ids">The names Windows uses, with how each one starts in a fresh Windows, in the words of sc.exe.</param>
internal sealed record WindowsService(string Name, string Description, params (string Id, string Start)[] Ids);

internal sealed record ServiceState(WindowsService Service, bool IsOn);

/// <summary>
/// Turns off services that many people do not need. Only well-known ones, because others look useless and break Windows.
/// Off means that nothing can start the service, not even Windows itself.
/// </summary>
internal static class WindowsServices
{
    private const string Automatic = "auto", Delayed = "delayed-auto", Manual = "demand", Disabled = "disabled";

    // The error codes of Windows, which sc.exe returns as they are.
    private const int AccessDenied = 5, AlreadyRunning = 1056, NotRunning = 1062, MarkedForDeletion = 1072;

    public static IReadOnlyList<WindowsService> Known { get; } =
    [
        new("Telemetry", "Sends usage data to Microsoft", ("DiagTrack", Automatic)),
        new("Error Reporting", "Sends reports about crashed programs to Microsoft", ("WerSvc", Manual)),
        new("Location", "Tells apps where you are and sets the time zone", ("lfsvc", Manual)),
        new("Downloaded Maps", "Keeps offline maps up to date", ("MapsBroker", Delayed)),
        new("Retail Demo", "Only for PCs on display in a shop", ("RetailDemo", Manual)),
        // Off from the start on Windows for home and office PCs, so on means that something turned it on.
        new("Remote Registry", "Lets other PCs change settings of this one. Off is safer", ("RemoteRegistry", Manual)),
        new("Xbox", "Needed for Game Pass, saved games and multiplayer",
            ("XblAuthManager", Manual), ("XblGameSave", Manual), ("XboxNetApiSvc", Manual)),
        new("Media Player Sharing", "Shares the music of the old player with other devices", ("WMPNetworkSvc", Manual)),
        new("Fax", "Sends and receives faxes", ("Fax", Manual)),
        new("Printing", "Off: nothing can be printed, not even to a PDF file", ("Spooler", Automatic)),
        new("Search Index", "Off: searching files and Outlook becomes slow", ("WSearch", Delayed)),
        new("SysMain", "Loads programs in advance. Can keep a hard drive busy", ("SysMain", Automatic)),
    ];

    public static IReadOnlyList<ServiceState> List() => List(new SystemRegistry());

    /// <summary>The known services that this Windows has.</summary>
    internal static IReadOnlyList<ServiceState> List(IRegistryReader registry) =>
        Known.Select(s => (Service: s, Starts: s.Ids.Select(i => CurrentStart(registry, i.Id)).OfType<string>().ToList()))
            .Where(s => s.Starts.Count > 0)
            .Select(s => new ServiceState(s.Service, s.Starts.Any(start => start != Disabled)))
            .ToList();

    /// <summary>Returns true if the change is finished only after a restart.</summary>
    public static bool Set(WindowsService service, bool on) => Set(
        service, on, new SystemRegistry(), OriginalValueStore.Default,
        (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(2)));

    internal static bool Set(WindowsService service, bool on, IRegistryReader registry, OriginalValueStore originals, PcBackup.Runner run)
    {
        var needsRestart = false;
        foreach (var (id, windowsDefault) in service.Ids)
        {
            // Those that are missing or already as wanted stay alone, also so that "disabled" is never saved as the original.
            if (CurrentStart(registry, id) is not { } current || (current != Disabled) == on)
            {
                continue;
            }
            needsRestart |= on ? TurnOn(id, windowsDefault, originals, run) : TurnOff(id, current, originals, run);
        }
        return needsRestart;
    }

    /// <summary>The services that KASPAR turned off and that still are.</summary>
    public static IReadOnlyList<WindowsService> TurnedOff(IRegistryReader registry, OriginalValueStore originals) =>
        Known.Where(s => s.Ids.Any(i => IsTurnedOff(i.Id, registry, originals))).ToList();

    private static bool IsTurnedOff(string id, IRegistryReader registry, OriginalValueStore originals) =>
        originals.Find(SavedId(id)) is not null && CurrentStart(registry, id) == Disabled;

    /// <summary>
    /// Unlike <see cref="Set(WindowsService, bool)"/> this leaves alone what was off before KASPAR. Returns true if the change
    /// is finished only after a restart.
    /// </summary>
    internal static bool PutBack(WindowsService service, IRegistryReader registry, OriginalValueStore originals, PcBackup.Runner run)
    {
        var needsRestart = false;
        foreach (var (id, windowsDefault) in service.Ids.Where(i => IsTurnedOff(i.Id, registry, originals)))
        {
            needsRestart |= TurnOn(id, windowsDefault, originals, run);
        }
        return needsRestart;
    }

    private static bool TurnOff(string id, string current, OriginalValueStore originals, PcBackup.Runner run)
    {
        originals.Save(new Dictionary<string, SavedValue?> { [SavedId(id)] = new(null, current) });
        Configure(id, Disabled, run);
        // net.exe also stops what depends on the service and waits for the end, but its exit code does not say why it failed.
        run("net.exe", $"stop {id} /y");
        return run("sc.exe", $"stop {id}") is not (0 or NotRunning);
    }

    private static bool TurnOn(string id, string windowsDefault, OriginalValueStore originals, PcBackup.Runner run)
    {
        var saved = originals.Find(SavedId(id))?.Text;
        // The file could be edited by hand, and this ends up in a command line.
        var start = saved is Automatic or Delayed or Manual ? saved : windowsDefault;
        Configure(id, start, run);
        originals.Remove([SavedId(id)]);
        // Windows starts the manual ones when something needs them.
        return start != Manual && run("sc.exe", $"start {id}") is not (0 or AlreadyRunning);
    }

    private static void Configure(string id, string start, PcBackup.Runner run)
    {
        var code = run("sc.exe", $"config {id} start= {start}");
        if (code != 0)
        {
            throw new InvalidOperationException(code switch
            {
                AccessDenied => "Windows does not allow it, or KASPAR does not run as administrator.",
                MarkedForDeletion => "Windows is removing this service. Restart the PC.",
                _ => $"Windows did not change the service {id} (error {code}).",
            });
        }
    }

    private static string SavedId(string id) => $@"Service\{id}";

    /// <summary>How the service starts, in the words of sc.exe, or null if this Windows does not have it.</summary>
    internal static string? CurrentStart(IRegistryReader registry, string id)
    {
        var key = $@"SYSTEM\CurrentControlSet\Services\{id}";
        return registry.ReadValue(RegistryHive.LocalMachine, key, "Start") switch
        {
            2 => registry.ReadValue(RegistryHive.LocalMachine, key, "DelayedAutostart") is 1 ? Delayed : Automatic,
            3 => Manual,
            4 => Disabled,
            _ => null,
        };
    }

    public static bool IsDisabled(string id) => CurrentStart(new SystemRegistry(), id) == Disabled;
}
