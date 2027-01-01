using KASPAR.Dialogs;
using KASPAR.Services;
using KASPAR.Services.Tweaks;

namespace KASPAR.Models;

/// <summary>
/// The tweak catalog, ported verbatim from the old web/index.html "categories" array.
/// </summary>
public static class ScriptCatalog
{
    public static IReadOnlyList<ScriptCategory> Categories { get; } = new List<ScriptCategory>
    {
        new()
        {
            Name = "Privacy & Ads",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "disableadid",
                    Name = "Disable Advertisement ID",
                    Description = "Stops Windows from using your ad targeting ID",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.AdvertisementId.Apply,
                    Revert = TweakLibrary.AdvertisementId.Revert,
                    Detect = TweakLibrary.AdvertisementId.GetState,
                    RegistryValues = TweakLibrary.AdvertisementId,
                    DocsAnchor = "disableadvertisementid",
                },
                new()
                {
                    Id = "startads",
                    Name = "Remove Start Menu Ads",
                    Description = "Remove sponsored app suggestions in Start menu",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.StartAds.Apply,
                    Revert = TweakLibrary.StartAds.Revert,
                    Detect = TweakLibrary.StartAds.GetState,
                    RegistryValues = TweakLibrary.StartAds,
                    DocsAnchor = "startads",
                },
                new()
                {
                    Id = "disabledynsrch",
                    Name = "Disable Dynamic Search",
                    Description = "Disables News/Articles in Start and Search",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.DynamicSearch.Apply,
                    Revert = TweakLibrary.DynamicSearch.Revert,
                    Detect = TweakLibrary.DynamicSearch.GetState,
                    RegistryValues = TweakLibrary.DynamicSearch,
                    DocsAnchor = "disabledynamicsearch",
                },
                new()
                {
                    Id = "lockscreenads",
                    Name = "Remove Lock Screen Ads",
                    Description = "Hides tips and suggestions on the lock screen",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.LockScreenAds.Apply,
                    Revert = TweakLibrary.LockScreenAds.Revert,
                    Detect = TweakLibrary.LockScreenAds.GetState,
                    RegistryValues = TweakLibrary.LockScreenAds,
                },
                new()
                {
                    Id = "setupreminders",
                    Name = "Disable Setup Reminders",
                    Description = "Stops Windows tips and requests to finish setting up",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.SetupReminders.Apply,
                    Revert = TweakLibrary.SetupReminders.Revert,
                    Detect = TweakLibrary.SetupReminders.GetState,
                    RegistryValues = TweakLibrary.SetupReminders,
                },
                new()
                {
                    Id = "explorerads",
                    Name = "Remove File Explorer Ads",
                    Description = "No offers for OneDrive and the like in File Explorer",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ExplorerAds.Apply,
                    Revert = TweakLibrary.ExplorerAds.Revert,
                    Detect = TweakLibrary.ExplorerAds.GetState,
                    RegistryValues = TweakLibrary.ExplorerAds,
                },
                new()
                {
                    Id = "feedback",
                    Name = "No Feedback Requests",
                    Description = "Windows no longer asks for your opinion",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.FeedbackRequests.Apply,
                    Revert = TweakLibrary.FeedbackRequests.Revert,
                    Detect = TweakLibrary.FeedbackRequests.GetState,
                    RegistryValues = TweakLibrary.FeedbackRequests,
                },
                new()
                {
                    Id = "activityhistory",
                    Name = "Disable Activity History",
                    Description = "Windows no longer records what you open",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ActivityHistory.Apply,
                    Revert = TweakLibrary.ActivityHistory.Revert,
                    Detect = TweakLibrary.ActivityHistory.GetState,
                    RegistryValues = TweakLibrary.ActivityHistory,
                },
                new()
                {
                    Id = "languagelist",
                    Name = "Hide Language List",
                    Description = "Turns off the Windows setting that shows it to websites",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.LanguageList.Apply,
                    Revert = TweakLibrary.LanguageList.Revert,
                    Detect = TweakLibrary.LanguageList.GetState,
                    RegistryValues = TweakLibrary.LanguageList,
                },
                new()
                {
                    Id = "apptracking",
                    Name = "Don't Track App Launches",
                    Description = "Also empties the most used apps in Start",
                    Tag = ScriptTag.Moderate,
                    Apply = TweakLibrary.AppLaunchTracking.Apply,
                    Revert = TweakLibrary.AppLaunchTracking.Revert,
                    Detect = TweakLibrary.AppLaunchTracking.GetState,
                    RegistryValues = TweakLibrary.AppLaunchTracking,
                },
                new()
                {
                    Id = "typinghistory",
                    Name = "No Typing Dictionary",
                    Description = "Windows no longer learns from what you type or write",
                    Tag = ScriptTag.Moderate,
                    Apply = TweakLibrary.TypingHistory.Apply,
                    Revert = TweakLibrary.TypingHistory.Revert,
                    Detect = TweakLibrary.TypingHistory.GetState,
                    RegistryValues = TweakLibrary.TypingHistory,
                },
                new()
                {
                    Id = "onlinespeech",
                    Name = "Disable Online Speech",
                    Description = "Your voice is not sent to Microsoft; no voice typing",
                    Tag = ScriptTag.Moderate,
                    Apply = TweakLibrary.OnlineSpeech.Apply,
                    Revert = TweakLibrary.OnlineSpeech.Revert,
                    Detect = TweakLibrary.OnlineSpeech.GetState,
                    RegistryValues = TweakLibrary.OnlineSpeech,
                },
                new()
                {
                    Id = "recall",
                    Name = "Disable Recall Snapshots",
                    Description = "Stops Recall from saving pictures of your screen",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.RecallSnapshots.Apply,
                    Revert = TweakLibrary.RecallSnapshots.Revert,
                    Detect = TweakLibrary.RecallSnapshots.GetState,
                    RegistryValues = TweakLibrary.RecallSnapshots,
                    MinBuild = WindowsBuild.Windows11Version24H2,
                    NeedsRestart = true,
                },
                new()
                {
                    Id = "clicktodo",
                    Name = "Disable Click to Do",
                    Description = "Removes the AI actions for what is on your screen",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ClickToDo.Apply,
                    Revert = TweakLibrary.ClickToDo.Revert,
                    Detect = TweakLibrary.ClickToDo.GetState,
                    RegistryValues = TweakLibrary.ClickToDo,
                    MinBuild = WindowsBuild.Windows11Version24H2,
                    NeedsRestart = true,
                },
                new()
                {
                    Id = "notepadai",
                    Name = "Remove AI from Notepad",
                    Description = "Hides Copilot and its writing tools in Notepad",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.NotepadAi.Apply,
                    Revert = TweakLibrary.NotepadAi.Revert,
                    Detect = TweakLibrary.NotepadAi.GetState,
                    RegistryValues = TweakLibrary.NotepadAi,
                    MinBuild = WindowsBuild.Windows11Version22H2,
                },
                new()
                {
                    Id = "paintai",
                    Name = "Remove AI from Paint",
                    Description = "No Cocreator, Image Creator or generative fill",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.PaintAi.Apply,
                    Revert = TweakLibrary.PaintAi.Revert,
                    Detect = TweakLibrary.PaintAi.GetState,
                    RegistryValues = TweakLibrary.PaintAi,
                    MinBuild = WindowsBuild.Windows11Version22H2,
                },
                new()
                {
                    Id = "browserai",
                    Name = "No AI Model in Browsers",
                    Description = "Edge and Chrome no longer download a large AI model",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.BrowserAiModel.Apply,
                    Revert = TweakLibrary.BrowserAiModel.Revert,
                    Detect = TweakLibrary.BrowserAiModel.GetState,
                    RegistryValues = TweakLibrary.BrowserAiModel,
                },
                new()
                {
                    Id = "apppermissions",
                    Name = "App Permissions",
                    Description = "Who may use your camera, microphone and location",
                    Tag = ScriptTag.Safe,
                    Dialog = AppPermissionsDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "localaccount",
                    Name = "Local Account Setup",
                    Description = "Helps you create a local account",
                    Tag = ScriptTag.Moderate,
                    Dialog = LocalAccountDialog.ShowAsync,
                    Interactive = true,
                    DocsAnchor = "localaccount",
                },
            },
        },
        new()
        {
            Name = "Apps & Updates",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "uninstallapps",
                    Name = "Uninstall Apps",
                    Description = "Removes apps that came with Windows or from the Store",
                    Tag = ScriptTag.Moderate,
                    Dialog = UninstallAppsDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "updateprograms",
                    Name = "Update Programs",
                    Description = "Finds new versions of your programs and installs them",
                    Tag = ScriptTag.Safe,
                    Dialog = UpdateProgramsDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "suggestedapps",
                    Name = "No Suggested App Installs",
                    Description = "Stops Windows from installing promoted apps by itself",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.SuggestedApps.Apply,
                    Revert = TweakLibrary.SuggestedApps.Revert,
                    Detect = TweakLibrary.SuggestedApps.GetState,
                    RegistryValues = TweakLibrary.SuggestedApps,
                },
                new()
                {
                    Id = "edgebackground",
                    Name = "Stop Edge in Background",
                    Description = "Edge no longer starts early or stays running when closed",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.EdgeBackground.Apply,
                    Revert = TweakLibrary.EdgeBackground.Revert,
                    Detect = TweakLibrary.EdgeBackground.GetState,
                    RegistryValues = TweakLibrary.EdgeBackground,
                    NeedsRestart = true,
                },
                new()
                {
                    Id = "windowsupdates",
                    Name = "Windows Updates",
                    Description = "Pauses updates or keeps your version of Windows",
                    Tag = ScriptTag.Moderate,
                    Interactive = true,
                    Dialog = WindowsUpdatesDialog.ShowAsync,
                },
                new()
                {
                    Id = "driverupdates",
                    Name = "No Driver Updates",
                    Description = "Windows Update no longer replaces your drivers",
                    Tag = ScriptTag.Moderate,
                    Apply = TweakLibrary.DriverUpdates.Apply,
                    Revert = TweakLibrary.DriverUpdates.Revert,
                    Detect = TweakLibrary.DriverUpdates.GetState,
                    RegistryValues = TweakLibrary.DriverUpdates,
                },
                new()
                {
                    Id = "updatesharing",
                    Name = "Don't Share Updates",
                    Description = "Stops sending downloaded updates to other PCs",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.UpdateSharing.Apply,
                    Revert = TweakLibrary.UpdateSharing.Revert,
                    Detect = TweakLibrary.UpdateSharing.GetState,
                    RegistryValues = TweakLibrary.UpdateSharing,
                },
                new()
                {
                    Id = "restartnotice",
                    Name = "Restart Notifications",
                    Description = "Windows tells you when an update needs a restart",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.RestartNotice.Apply,
                    Revert = TweakLibrary.RestartNotice.Revert,
                    Detect = TweakLibrary.RestartNotice.GetState,
                    RegistryValues = TweakLibrary.RestartNotice,
                },
                new()
                {
                    Id = "windowsfeatures",
                    Name = "Windows Features",
                    Description = "Adds or removes parts such as WSL, Sandbox or old .NET",
                    Tag = ScriptTag.Moderate,
                    Dialog = WindowsFeaturesDialog.ShowAsync,
                    Interactive = true,
                },
            },
        },
        new()
        {
            Name = "UI & Shell Tweaks",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "classicroclick",
                    Name = "Classic Right-Click Menu",
                    Description = "Restores the full context menu (Win10)",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ClassicRClickApply,
                    Revert = TweakLibrary.ClassicRClickRevert,
                    Detect = TweakLibrary.ClassicRClickState,
                    RegistryValues = TweakLibrary.ClassicRClickValues,
                    MinBuild = WindowsBuild.Windows11,
                    DocsAnchor = "rmenu",
                },
                new()
                {
                    Id = "detailedsd",
                    Name = "Detailed Shutdown",
                    Description = "Shows you what's happening on shutdown",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.DetailedShutdown.Apply,
                    Revert = TweakLibrary.DetailedShutdown.Revert,
                    Detect = TweakLibrary.DetailedShutdown.GetState,
                    RegistryValues = TweakLibrary.DetailedShutdown,
                    DocsAnchor = "detailedshutdown",
                },
                new()
                {
                    Id = "endtask",
                    Name = "Enable End Task",
                    Description = "Adds End Task option to taskbar",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.EndTask.Apply,
                    Revert = TweakLibrary.EndTask.Revert,
                    Detect = TweakLibrary.EndTask.GetState,
                    RegistryValues = TweakLibrary.EndTask,
                    MinBuild = WindowsBuild.Windows11Version22H2,
                    DocsAnchor = "endtask",
                },
                new()
                {
                    Id = "dropfileremove",
                    Name = "Remove Drop File prompt",
                    Description = "Disable drag-and-drop window",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.DropFileRemove.Apply,
                    Revert = TweakLibrary.DropFileRemove.Revert,
                    Detect = TweakLibrary.DropFileRemove.GetState,
                    RegistryValues = TweakLibrary.DropFileRemove,
                    MinBuild = WindowsBuild.Windows11Version22H2,
                    NeedsRestart = true,
                    DocsAnchor = "dropfileremove",
                },
                new()
                {
                    Id = "stickykeys",
                    Name = "Disable Sticky Keys Shortcut",
                    Description = "Stops the Shift x5 popup from enabling Sticky Keys",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.StickyKeysApply,
                    Revert = TweakLibrary.StickyKeysRevert,
                    Detect = TweakLibrary.StickyKeysHotkey.GetState,
                    RegistryValues = TweakLibrary.StickyKeysHotkey,
                },
                new()
                {
                    Id = "darkmode",
                    Name = "Dark Mode",
                    Description = "Makes Windows and apps dark",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.DarkMode.Apply,
                    Revert = TweakLibrary.DarkMode.Revert,
                    Detect = TweakLibrary.DarkMode.GetState,
                    RegistryValues = TweakLibrary.DarkMode,
                },
                new()
                {
                    Id = "transparency",
                    Name = "Disable Transparency",
                    Description = "Makes the taskbar and windows solid",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.Transparency.Apply,
                    Revert = TweakLibrary.Transparency.Revert,
                    Detect = TweakLibrary.Transparency.GetState,
                    RegistryValues = TweakLibrary.Transparency,
                },
                new()
                {
                    Id = "alttab",
                    Name = "No Browser Tabs in Alt+Tab",
                    Description = "Alt+Tab shows only windows, not Edge tabs",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.AltTabWindowsOnly.Apply,
                    Revert = TweakLibrary.AltTabWindowsOnly.Revert,
                    Detect = TweakLibrary.AltTabWindowsOnly.GetState,
                    RegistryValues = TweakLibrary.AltTabWindowsOnly,
                    MinBuild = WindowsBuild.Windows10Version20H2,
                },
                new()
                {
                    Id = "fastermenus",
                    Name = "Faster Menus",
                    Description = "Submenus open almost without a delay",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.FasterMenus.Apply,
                    Revert = TweakLibrary.FasterMenus.Revert,
                    Detect = TweakLibrary.FasterMenus.GetState,
                    RegistryValues = TweakLibrary.FasterMenus,
                },
                new()
                {
                    Id = "clipboardhistory",
                    Name = "Clipboard History",
                    Description = "Win+V shows the last things you copied",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ClipboardHistory.Apply,
                    Revert = TweakLibrary.ClipboardHistory.Revert,
                    Detect = TweakLibrary.ClipboardHistory.GetState,
                    RegistryValues = TweakLibrary.ClipboardHistory,
                    NeedsRestart = true,
                },
            },
        },
        new()
        {
            Name = "File Explorer & Taskbar",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "fileext",
                    Name = "Show File Extensions",
                    Description = "Shows .txt, .exe and the like in file names",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.FileExtensions.Apply,
                    Revert = TweakLibrary.FileExtensions.Revert,
                    Detect = TweakLibrary.FileExtensions.GetState,
                    RegistryValues = TweakLibrary.FileExtensions,
                },
                new()
                {
                    Id = "hiddenfiles",
                    Name = "Show Hidden Files",
                    Description = "Shows hidden files and folders in File Explorer",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.HiddenFiles.Apply,
                    Revert = TweakLibrary.HiddenFiles.Revert,
                    Detect = TweakLibrary.HiddenFiles.GetState,
                    RegistryValues = TweakLibrary.HiddenFiles,
                },
                new()
                {
                    Id = "thispc",
                    Name = "Open Explorer to This PC",
                    Description = "File Explorer starts with your drives, not Home",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.OpenToThisPc.Apply,
                    Revert = TweakLibrary.OpenToThisPc.Revert,
                    Detect = TweakLibrary.OpenToThisPc.GetState,
                    RegistryValues = TweakLibrary.OpenToThisPc,
                },
                new()
                {
                    Id = "taskbarleft",
                    Name = "Left-Aligned Taskbar",
                    Description = "Moves the Start button to the left (Win11)",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.TaskbarLeft.Apply,
                    Revert = TweakLibrary.TaskbarLeft.Revert,
                    Detect = TweakLibrary.TaskbarLeft.GetState,
                    RegistryValues = TweakLibrary.TaskbarLeft,
                    MinBuild = WindowsBuild.Windows11,
                },
                new()
                {
                    Id = "clockseconds",
                    Name = "Seconds in the Clock",
                    Description = "Shows seconds in the taskbar clock",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.ClockSeconds.Apply,
                    Revert = TweakLibrary.ClockSeconds.Revert,
                    Detect = TweakLibrary.ClockSeconds.GetState,
                    RegistryValues = TweakLibrary.ClockSeconds,
                },
                new()
                {
                    Id = "widgets",
                    Name = "Remove Widgets",
                    Description = "Removes the Widgets board and its taskbar button",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.Widgets.Apply,
                    Revert = TweakLibrary.Widgets.Revert,
                    Detect = TweakLibrary.Widgets.GetState,
                    RegistryValues = TweakLibrary.Widgets,
                    MinBuild = WindowsBuild.Windows11,
                    NeedsRestart = true,
                },
                new()
                {
                    Id = "taskbarsearch",
                    Name = "Hide Taskbar Search",
                    Description = "Removes the search box; press Win+S to search",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.TaskbarSearch.Apply,
                    Revert = TweakLibrary.TaskbarSearch.Revert,
                    Detect = TweakLibrary.TaskbarSearch.GetState,
                    RegistryValues = TweakLibrary.TaskbarSearch,
                },
                new()
                {
                    Id = "taskview",
                    Name = "Hide Task View Button",
                    Description = "Removes the button; Win+Tab still works",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.TaskView.Apply,
                    Revert = TweakLibrary.TaskView.Revert,
                    Detect = TweakLibrary.TaskView.GetState,
                    RegistryValues = TweakLibrary.TaskView,
                },
                new()
                {
                    Id = "compactview",
                    Name = "Compact File Lists",
                    Description = "Less space between files in File Explorer (Win11)",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.CompactView.Apply,
                    Revert = TweakLibrary.CompactView.Revert,
                    Detect = TweakLibrary.CompactView.GetState,
                    RegistryValues = TweakLibrary.CompactView,
                    MinBuild = WindowsBuild.Windows11,
                },
                new()
                {
                    Id = "contextmenu",
                    Name = "Right-Click Menu Items",
                    Description = "Hides entries that programs added to the menu",
                    Tag = ScriptTag.Safe,
                    Dialog = ContextMenuDialog.ShowAsync,
                    Interactive = true,
                },
            },
        },
        new()
        {
            Name = "System & Performance",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "powerplan",
                    Name = "Power Plan Manager",
                    Description = "Switch to high-performance or battery saver anytime",
                    Tag = ScriptTag.Safe,
                    Dialog = PowerPlanDialog.ShowAsync,
                    Interactive = true,
                    DocsAnchor = "powerplan",
                },
                new()
                {
                    Id = "sleepbattery",
                    Name = "Sleep & Battery",
                    Description = "Why the PC wakes up or stays awake, and battery wear",
                    Tag = ScriptTag.Safe,
                    Dialog = SleepBatteryDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "startupapps",
                    Name = "Startup Apps",
                    Description = "Choose which programs start with Windows",
                    Tag = ScriptTag.Safe,
                    Dialog = StartupAppsDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "services",
                    Name = "Background Services",
                    Description = "Turns off telemetry, Xbox, fax and others you do not use",
                    Tag = ScriptTag.Moderate,
                    Dialog = BackgroundServicesDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "freeupspace",
                    Name = "Free Up Space",
                    Description = "Shows and deletes temporary files, old updates and more",
                    Tag = ScriptTag.Moderate,
                    Dialog = FreeUpSpaceDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "spaceusage",
                    Name = "What Uses My Space",
                    Description = "Finds the folders and files that fill up your drive",
                    Tag = ScriptTag.Safe,
                    Dialog = SpaceUsageDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "drives",
                    Name = "Drives & BitLocker",
                    Description = "Shows failing or worn drives and your recovery keys",
                    Tag = ScriptTag.Safe,
                    Dialog = DrivesDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "crashes",
                    Name = "Crash History",
                    Description = "Why Windows or a program crashed, and what may help",
                    Tag = ScriptTag.Safe,
                    Dialog = CrashHistoryDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "devsetupregion",
                    Name = "Device Setup Region",
                    Description = "Bypass region-locked Windows features",
                    Tag = ScriptTag.Moderate,
                    Dialog = DeviceSetupRegionDialog.ShowAsync,
                    Interactive = true,
                    DocsAnchor = "devicesetupregion",
                },
                new()
                {
                    Id = "localsearch",
                    Name = "Local Search Only",
                    Description = "Restrict Windows Search to local files only",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.LocalSearch.Apply,
                    Revert = TweakLibrary.LocalSearch.Revert,
                    Detect = TweakLibrary.LocalSearch.GetState,
                    RegistryValues = TweakLibrary.LocalSearch,
                    DocsAnchor = "localsearch",
                },
                new()
                {
                    // No Detect: Windows Update may rewrite this value itself, so it does not prove what the user chose.
                    Id = "shutdownnoupdate",
                    Name = "Shutdown & Don't Update",
                    Description = "Control whether Windows forces updates on shutdown",
                    Tag = ScriptTag.Moderate,
                    Dialog = ShutdownFlyoutDialog.ShowAsync,
                    Interactive = true,
                    DocsAnchor = "shutdownanddontupdate",
                },
                new()
                {
                    Id = "askcopilotdisable",
                    Name = "Remove ask Copilot",
                    Description = "Removes the \"Ask Copilot\" option from the context menu.",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.AskCopilot.Apply,
                    Revert = TweakLibrary.AskCopilot.Revert,
                    Detect = TweakLibrary.AskCopilot.GetState,
                    RegistryValues = TweakLibrary.AskCopilot,
                    NeedsRestart = true,
                    DocsAnchor = "askcopilotdisable",
                },
                new()
                {
                    // No Detect: a one-off action; apps and the user move the volume freely afterwards.
                    Id = "micvolume",
                    Name = "Max Microphone Volume",
                    Description = "Sets your microphone volume to 100% and unmutes it",
                    Tag = ScriptTag.Safe,
                    Apply = MicrophoneVolume.Apply,
                    Revert = MicrophoneVolume.Revert,
                    HasSavedChange = MicrophoneVolume.HasSaved,
                    DocsAnchor = "micvolume",
                },
                new()
                {
                    Id = "gamerecording",
                    Name = "Disable Game Recording",
                    Description = "Stops Game Bar from recording in the background",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.GameRecording.Apply,
                    Revert = TweakLibrary.GameRecording.Revert,
                    Detect = TweakLibrary.GameRecording.GetState,
                    RegistryValues = TweakLibrary.GameRecording,
                },
                new()
                {
                    Id = "mouseaccel",
                    Name = "Disable Mouse Acceleration",
                    Description = "The pointer moves as far as your hand does",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.MouseAcceleration.Apply,
                    Revert = TweakLibrary.MouseAcceleration.Revert,
                    Detect = TweakLibrary.MouseAcceleration.GetState,
                    RegistryValues = TweakLibrary.MouseAcceleration,
                },
                new()
                {
                    Id = "faststartup",
                    Name = "Disable Fast Startup",
                    Description = "Shuts the PC down fully, useful for dual boot",
                    Tag = ScriptTag.Moderate,
                    Apply = TweakLibrary.FastStartup.Apply,
                    Revert = TweakLibrary.FastStartup.Revert,
                    Detect = TweakLibrary.FastStartup.GetState,
                    RegistryValues = TweakLibrary.FastStartup,
                },
                new()
                {
                    Id = "longpaths",
                    Name = "Enable Long Paths",
                    Description = "Allows file paths longer than 260 characters",
                    Tag = ScriptTag.Safe,
                    Apply = TweakLibrary.LongPaths.Apply,
                    Revert = TweakLibrary.LongPaths.Revert,
                    Detect = TweakLibrary.LongPaths.GetState,
                    RegistryValues = TweakLibrary.LongPaths,
                    NeedsRestart = true,
                },
            },
        },
        new()
        {
            Name = "Network & Repair",
            Scripts = new List<ScriptDefinition>
            {
                new()
                {
                    Id = "dnsservers",
                    Name = "DNS Servers",
                    Description = "Faster lookups, or blocks ads and malware everywhere",
                    Tag = ScriptTag.Moderate,
                    Dialog = DnsServersDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "fixproblems",
                    Name = "Fix Problems",
                    Description = "Repairs printing, Windows Update, the network and more",
                    Tag = ScriptTag.Moderate,
                    Dialog = FixProblemsDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "pcbackup",
                    Name = "Back Up for Reinstall",
                    Description = "Saves drivers, Wi-Fi networks and which programs you have",
                    Tag = ScriptTag.Safe,
                    Dialog = PcBackupDialog.ShowAsync,
                    Interactive = true,
                },
                new()
                {
                    Id = "securitycheck",
                    Name = "Security Check",
                    Description = "Finds protection that is off and traces of viruses",
                    Tag = ScriptTag.Moderate,
                    Dialog = SecurityCheckDialog.ShowAsync,
                    Interactive = true,
                },
            },
        },
    };
}
