namespace KASPAR.Services.Tweaks;

/// <summary>A part of Windows that can be turned on or off.</summary>
/// <param name="Id">The name DISM uses. Its state is shown, and turning it off also turns off everything below it.</param>
/// <param name="TurnOnId">What to turn on instead of <paramref name="Id"/>, where that alone would be too much or too little.</param>
internal sealed record OptionalFeature(string Id, string Name, string Description, string? TurnOnId = null);

/// <param name="IsPending">Windows finishes the last change to it at the next restart.</param>
internal sealed record FeatureState(OptionalFeature Feature, bool IsOn, bool IsPending);

/// <summary>
/// The well-known ones among the Windows features, which Windows itself lists without a word on what most of them do.
/// Uses DISM, which comes with Windows.
/// </summary>
internal static class OptionalFeatures
{
    private const int RestartRequired = 3010;

    /// <summary>Some are downloaded first. Stopping DISM halfway is worse than a long wait.</summary>
    private static readonly TimeSpan Long = TimeSpan.FromHours(2);

    public static IReadOnlyList<OptionalFeature> Known { get; } =
    [
        new("NetFx3", ".NET Framework 3.5", "Needed by many older programs. Is downloaded from Microsoft"),
        new("DirectPlay", "DirectPlay", "Needed by some games from before 2008"),
        new("Microsoft-Windows-Subsystem-Linux", "Windows Subsystem for Linux", "Runs Linux programs. Turn on Virtual Machine Platform too"),
        new("VirtualMachinePlatform", "Virtual Machine Platform", "Needed by WSL 2 and some Android emulators"),
        new("Containers-DisposableClientVM", "Windows Sandbox", "A clean Windows in a window, to try programs safely"),
        new("Microsoft-Hyper-V-All", "Hyper-V", "Virtual machines from Microsoft. Can slow down other virtual machine programs", "Microsoft-Hyper-V"),
        new("Recall", "Recall", "Searches pictures of your screen, on Copilot+ PCs. Off removes it from Windows"),
        new("WindowsMediaPlayer", "Windows Media Player Legacy", "The old player, which can still copy music from CDs"),
        new("Printing-PrintToPDFServices-Features", "Microsoft Print to PDF", "The printer that saves as a PDF file"),
        new("Printing-XPSServices-Features", "XPS Document Writer", "The printer for XPS files, which hardly anything uses"),
        new("WorkFolders-Client", "Work Folders", "Syncs files with the server of a company"),
        new("TelnetClient", "Telnet Client", "Command to reach old devices. Sends everything unencrypted"),
        // The client is for reaching old devices. Nobody needs this PC to offer its own files that way.
        new("SMB1Protocol", "SMB 1.0", "For network drives from before 2010. Unsafe, leave it off if you can", "SMB1Protocol-Client"),
        new("MicrosoftWindowsPowerShellV2Root", "PowerShell 2.0", "Outdated and skips security checks. Off is safer"),
    ];

    /// <summary>The known features that this edition of Windows has. Takes several seconds.</summary>
    public static IReadOnlyList<FeatureState> List()
    {
        var (code, text) = SystemCommand.Read("dism.exe", "/Online /English /Get-Features /Format:List", TimeSpan.FromMinutes(5));
        if (code != 0)
        {
            throw new InvalidOperationException($"Windows did not list its features: {DescribeError(code)}");
        }
        return Parse(text);
    }

    internal static IReadOnlyList<FeatureState> Parse(string text)
    {
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? id = null;
        foreach (var line in text.Split('\n'))
        {
            if (ValueOf(line, "Feature Name") is { } name)
            {
                id = name;
            }
            else if (id is not null && ValueOf(line, "State") is { } state)
            {
                states[id] = state;
                id = null;
            }
        }
        return Known.Where(f => states.ContainsKey(f.Id))
            .Select(f => new FeatureState(f,
                IsOn: states[f.Id] is "Enabled" or "Enable Pending",
                IsPending: states[f.Id].EndsWith("Pending", StringComparison.Ordinal)))
            .ToList();
    }

    /// <summary>The text after "label :", or null if the line is about something else.</summary>
    private static string? ValueOf(string line, string label) =>
        line.Split(':', 2) is [var before, var after] && before.Trim() == label ? after.Trim() : null;

    /// <summary>Returns true if the change is finished only after a restart.</summary>
    public static bool Set(OptionalFeature feature, bool on, Action<int> percent)
    {
        var code = SystemCommand.Run("dism.exe", Arguments(feature, on), Long, percent);
        return code switch
        {
            0 => false,
            RestartRequired => true,
            _ => throw new InvalidOperationException(DescribeError(code)),
        };
    }

    /// <summary>Also remembers whether it was on before KASPAR.</summary>
    /// <param name="set">What changes it: <see cref="Set(OptionalFeature, bool, Action{int})"/>.</param>
    internal static bool Set(FeatureState state, bool on, OriginalValueStore originals, Func<OptionalFeature, bool, bool> set)
    {
        var needsRestart = false;
        SwitchMemory.Change(originals, SavedPrefix + state.Feature.Id, state.Feature.Name, state.IsOn ? 1 : 0, on ? 1 : 0,
            () => needsRestart = set(state.Feature, on));
        return needsRestart;
    }

    private const string SavedPrefix = @"Feature\";

    /// <summary>The features that KASPAR turned on or off and that still are.</summary>
    /// <param name="list">Takes several seconds, so it is only asked if there is something to look for.</param>
    internal static IReadOnlyList<FeatureState> Changed(OriginalValueStore originals, Func<IReadOnlyList<FeatureState>> list) =>
        originals.Ids(SavedPrefix).Count == 0
            ? []
            : list().Where(f => originals.Find(SavedPrefix + f.Feature.Id)?.Number is { } before && before != (f.IsOn ? 1 : 0)).ToList();

    /// <summary>/All also turns on what the feature is part of; without it DISM refuses.</summary>
    internal static string Arguments(OptionalFeature feature, bool on) => on
        ? $"/Online /Enable-Feature /FeatureName:{feature.TurnOnId ?? feature.Id} /All /NoRestart"
        : $"/Online /Disable-Feature /FeatureName:{feature.Id} /NoRestart";

    internal static string DescribeError(int code) => unchecked((uint)code) switch
    {
        5 or 740 => "Access denied - run KASPAR as administrator.",
        0x800F081F or 0x800F0906 or 0x800F0907 or 0x800F0950 or 0x800F0954 =>
            "Windows could not download it. Check the internet connection and that Windows Update is not paused or blocked.",
        var other => $"DISM reported error 0x{other:X8}, see Logs\\DISM\\dism.log in the Windows folder.",
    };
}
