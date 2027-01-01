namespace KASPAR.Services;

/// <summary>A ready-made set of tweaks for one purpose. Works like a profile file, with the same preview.</summary>
internal sealed record TweakPreset(string Name, string Description, IReadOnlyList<string> Tweaks)
{
    public TweakProfile ToProfile() => TweakProfile.FromIds(Tweaks);

    public static IReadOnlyList<TweakPreset> All { get; } =
    [
        new("Less ads and tracking", "Turns off ads, suggestions, feedback requests, web results in Search, activity history and Recall snapshots.",
            ["disableadid", "startads", "disabledynsrch", "lockscreenads", "setupreminders", "explorerads", "feedback",
                "activityhistory", "languagelist", "suggestedapps", "recall", "localsearch"]),
        new("Less AI", "Turns off Recall snapshots, Click to Do and the AI in Notepad, Paint, the right-click menu and browsers.",
            ["recall", "clicktodo", "notepadai", "paintai", "browserai", "askcopilotdisable"]),
        new("Cleaner taskbar and menus", "Removes things Windows 11 added and brings the full right-click menu back.",
            ["classicroclick", "widgets", "askcopilotdisable", "dropfileremove", "disabledynsrch", "taskview"]),
        new("Power user", "Shows what Windows hides: file extensions, hidden files, End Task, shutdown details and copied items.",
            ["fileext", "hiddenfiles", "thispc", "endtask", "detailedsd", "longpaths", "clipboardhistory"]),
        new("Gaming", "Stops popups, background recording and mouse acceleration while you play.",
            ["stickykeys", "gamerecording", "setupreminders", "mouseaccel"]),
    ];
}
