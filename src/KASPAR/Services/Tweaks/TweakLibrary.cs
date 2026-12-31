using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// The tweaks themselves - ported 1:1 from the former PyInstaller scripts in scripts/apply and scripts/revert.
/// KASPAR relaunches itself elevated at startup, so no per-tweak UAC handling is needed here.
/// </summary>
internal static class TweakLibrary
{
    private const RegistryHive HKCU = RegistryHive.CurrentUser;
    private const RegistryHive HKLM = RegistryHive.LocalMachine;

    private const string ContentDeliveryManager = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string ExplorerAdvanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string MouseKey = @"Control Panel\Mouse";
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string SystemPolicies = @"Software\Policies\Microsoft\Windows\System";
    private const string InputPersonalization = @"Software\Microsoft\InputPersonalization";
    private const string PaintPolicies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint";
    private const string ClassicMenuClsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    public static readonly RegistryTweak AdvertisementId = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1),
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1),
        RegValue.Dword(HKCU, ContentDeliveryManager, "SubscribedContent-338393Enabled", 0, 1),
        RegValue.Dword(HKCU, ContentDeliveryManager, "SubscribedContent-353694Enabled", 0, 1),
        RegValue.Dword(HKLM, @"Software\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null)); // a policy: absent by default

    /// <summary>The first value is the switch of Windows 10; the one of Windows 11 is called recommendations for tips and new apps.</summary>
    public static readonly RegistryTweak StartAds = new(
        RegValue.Dword(HKCU, ContentDeliveryManager, "SystemPaneSuggestionsEnabled", 0, 1),
        RegValue.Dword(HKCU, ExplorerAdvanced, "Start_IrisRecommendations", 0, null));

    public static readonly RegistryTweak DynamicSearch = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, 1));

    public static readonly RegistryTweak DetailedShutdown = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "VerboseStatus", 1, null));

    public static readonly RegistryTweak EndTask = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", "TaskbarEndTask", 1, null));

    public static readonly RegistryTweak DropFileRemove = new(
        RegValue.Dword(HKLM, @"SYSTEM\CurrentControlSet\Control\FeatureManagement\Overrides\14\3895955085", "EnabledState", 1, null),
        RegValue.Dword(HKLM, @"SYSTEM\CurrentControlSet\Control\FeatureManagement\Overrides\14\3895955085", "EnabledStateOptions", 0, null));

    public static readonly RegistryTweak LocalSearch = new(
        RegValue.Dword(HKCU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null),
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null));

    public static readonly RegistryTweak AskCopilot = new(
        RegValue.Str(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked", "{CB3B0003-8088-4EDE-8769-8B354AB2FF8C}", "", null),
        RegValue.Str(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked", "{241F3F77-3B9E-4C64-8E2E-1A7C62C2F1AE}", "", null));

    public static readonly RegistryTweak LockScreenAds = new(
        RegValue.Dword(HKCU, ContentDeliveryManager, "RotatingLockScreenOverlayEnabled", 0, 1),
        RegValue.Dword(HKCU, ContentDeliveryManager, "SubscribedContent-338387Enabled", 0, 1));

    public static readonly RegistryTweak SetupReminders = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0, null),
        RegValue.Dword(HKCU, ContentDeliveryManager, "SubscribedContent-338389Enabled", 0, 1));

    /// <summary>File Explorer calls them sync provider notifications. OneDrive shows its offers there.</summary>
    public static readonly RegistryTweak ExplorerAds = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "ShowSyncProviderNotifications", 0, null)) { Notify = RefreshExplorer };

    /// <summary>The policy "Do not show feedback notifications".</summary>
    public static readonly RegistryTweak FeedbackRequests = new(
        RegValue.Dword(HKLM, @"Software\Policies\Microsoft\Windows\DataCollection", "DoNotShowFeedbackNotifications", 1, null));

    public static readonly RegistryTweak ActivityHistory = new(
        RegValue.Dword(HKLM, SystemPolicies, "EnableActivityFeed", 0, null),
        RegValue.Dword(HKLM, SystemPolicies, "PublishUserActivities", 0, null),
        RegValue.Dword(HKLM, SystemPolicies, "UploadUserActivities", 0, null));

    public static readonly RegistryTweak LanguageList = new(
        RegValue.Dword(HKCU, @"Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, null));

    /// <summary>"Let Windows track app launches". Start needs it for its list of most used apps.</summary>
    public static readonly RegistryTweak AppLaunchTracking = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "Start_TrackProgs", 0, null));

    /// <summary>The personal dictionary that Windows builds from what is typed and written by hand.</summary>
    public static readonly RegistryTweak TypingHistory = new(
        RegValue.Dword(HKCU, InputPersonalization, "RestrictImplicitTextCollection", 1, 0),
        RegValue.Dword(HKCU, InputPersonalization, "RestrictImplicitInkCollection", 1, 0));

    /// <summary>Voice typing sends the recording to Microsoft and does not work without it.</summary>
    public static readonly RegistryTweak OnlineSpeech = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, null));

    /// <summary>Without it Windows adds promoted apps to Start by itself, mostly on a new account.</summary>
    public static readonly RegistryTweak SuggestedApps = new(
        RegValue.Dword(HKCU, ContentDeliveryManager, "SilentInstalledAppsEnabled", 0, 1));

    /// <summary>Policies, because Edge keeps its own settings in a protected file. Edge then says that it is managed.</summary>
    public static readonly RegistryTweak EdgeBackground = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null),
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null));

    /// <summary>0 downloads updates from Microsoft only, without other PCs on the network or the internet.</summary>
    public static readonly RegistryTweak UpdateSharing = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, null));

    /// <summary>The policy "Do not include drivers with Windows Updates".</summary>
    public static readonly RegistryTweak DriverUpdates = new(
        RegValue.Dword(HKLM, WindowsUpdates.PolicyPath, "ExcludeWUDriversInQualityUpdate", 1, null));

    /// <summary>"Notify me when a restart is required" in the advanced options of Windows Update.</summary>
    public static readonly RegistryTweak RestartNotice = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings", "RestartNotificationsAllowed2", 1, null));

    public static readonly RegistryTweak RecallSnapshots = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null));

    public static readonly RegistryTweak ClickToDo = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableClickToDo", 1, null));

    public static readonly RegistryTweak NotepadAi = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", 1, null));

    /// <summary>Everything Paint has a policy for. Generative erase and removing the background have none.</summary>
    public static readonly RegistryTweak PaintAi = new(
        RegValue.Dword(HKLM, PaintPolicies, "DisableCocreator", 1, null),
        RegValue.Dword(HKLM, PaintPolicies, "DisableGenerativeFill", 1, null),
        RegValue.Dword(HKLM, PaintPolicies, "DisableImageCreator", 1, null));

    /// <summary>1 is "do not download model"; the browser then also deletes the one it has. Both say that they are managed.</summary>
    public static readonly RegistryTweak BrowserAiModel = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Edge", "GenAILocalFoundationalModelSettings", 1, null),
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Google\Chrome", "GenAILocalFoundationalModelSettings", 1, null));

    public static readonly RegistryTweak DarkMode = new(
        RegValue.Dword(HKCU, Personalize, "AppsUseLightTheme", 0, 1),
        RegValue.Dword(HKCU, Personalize, "SystemUsesLightTheme", 0, 1))
    {
        Notify = () => BroadcastSettingChange("ImmersiveColorSet"),
    };

    public static readonly RegistryTweak Transparency = new(
        RegValue.Dword(HKCU, Personalize, "EnableTransparency", 0, 1))
    {
        Notify = () => BroadcastSettingChange("ImmersiveColorSet"),
    };

    /// <summary>3 is "do not show tabs"; without the value Windows mixes recent Edge tabs in.</summary>
    public static readonly RegistryTweak AltTabWindowsOnly = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "MultiTaskingAltTabFilter", 3, null));

    /// <summary>Milliseconds a menu waits before it opens a submenu; not 0, so the pointer can still cross other entries.</summary>
    public static readonly RegistryTweak FasterMenus = new(
        RegValue.Str(HKCU, DesktopKey, "MenuShowDelay", "100", "400")) { Notify = RefreshMenuDelay };

    public static readonly RegistryTweak ClipboardHistory = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Clipboard", "EnableClipboardHistory", 1, null));

    public static readonly RegistryTweak FileExtensions = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "HideFileExt", 0, 1)) { Notify = RefreshExplorer };

    /// <summary>2 is "do not show"; Windows does not use 0.</summary>
    public static readonly RegistryTweak HiddenFiles = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "Hidden", 1, 2)) { Notify = RefreshExplorer };

    public static readonly RegistryTweak OpenToThisPc = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "LaunchTo", 1, null));

    public static readonly RegistryTweak TaskbarLeft = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "TaskbarAl", 0, null)) { Notify = RefreshTaskbar };

    public static readonly RegistryTweak ClockSeconds = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "ShowSecondsInSystemClock", 1, null)) { Notify = RefreshTaskbar };

    public static readonly RegistryTweak TaskbarSearch = new(
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 0, null)) { Notify = RefreshTaskbar };

    public static readonly RegistryTweak TaskView = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "ShowTaskViewButton", 0, 1)) { Notify = RefreshTaskbar };

    public static readonly RegistryTweak CompactView = new(
        RegValue.Dword(HKCU, ExplorerAdvanced, "UseCompactMode", 1, 0)) { Notify = RefreshExplorer };

    /// <summary>The policy, because Windows refuses to let programs write the per-user TaskbarDa value.</summary>
    public static readonly RegistryTweak Widgets = new(
        RegValue.Dword(HKLM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null));

    public static readonly RegistryTweak FastStartup = new(
        RegValue.Dword(HKLM, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, 1));

    public static readonly RegistryTweak GameRecording = new(
        RegValue.Dword(HKCU, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
        RegValue.Dword(HKCU, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, 1));

    public static readonly RegistryTweak LongPaths = new(
        RegValue.Dword(HKLM, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1, 0));

    /// <summary>The same three values as "Enhance pointer precision" in the mouse settings.</summary>
    public static readonly RegistryTweak MouseAcceleration = new(
        RegValue.Str(HKCU, MouseKey, "MouseSpeed", "0", "1"),
        RegValue.Str(HKCU, MouseKey, "MouseThreshold1", "0", "6"),
        RegValue.Str(HKCU, MouseKey, "MouseThreshold2", "0", "10")) { Notify = RefreshMouse };

    /// <summary>The session belongs to the signed-in user. True if their settings could not be reached and those of the account KASPAR runs as were changed.</summary>
    private static bool WroteToAnotherAccount => SignedInUser.Other is { Sid: null };

    private static void SayAfterSignIn()
    {
        // Windows may not let another account change the session. The page says so already, and the setting is saved.
        if (SignedInUser.Other is null)
        {
            throw new NotVisibleYetException("It takes effect after you sign out and in again.");
        }
    }

    /// <summary>Hands the saved values to the running session, which otherwise reads them only at sign-in.</summary>
    private static void RefreshMouse()
    {
        if (WroteToAnotherAccount)
        {
            return;
        }

        const uint setMouse = 0x0004; // SPI_SETMOUSE
        var registry = new SystemRegistryReader();
        // In the order Windows expects them.
        var values = new[] { "MouseThreshold1", "MouseThreshold2", "MouseSpeed" }
            .Select(name => int.TryParse(registry.ReadValue(HKCU, MouseKey, name) as string, out var value) ? value : 0)
            .ToArray();
        if (!SystemParametersInfo(setMouse, 0, values, 0))
        {
            SayAfterSignIn();
        }
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, int[]? values, uint winIni);

    /// <summary>Hands the saved delay to the running session, for the same reason as <see cref="RefreshMouse"/>.</summary>
    private static void RefreshMenuDelay()
    {
        if (WroteToAnotherAccount)
        {
            return;
        }

        const uint setMenuShowDelay = 0x006B; // SPI_SETMENUSHOWDELAY
        var saved = new SystemRegistryReader().ReadValue(HKCU, DesktopKey, "MenuShowDelay") as string;
        if (!SystemParametersInfo(setMenuShowDelay, uint.TryParse(saved, out var delay) ? delay : 400, null, 0))
        {
            SayAfterSignIn();
        }
    }

    private static void RefreshTaskbar() => BroadcastSettingChange("TraySettings");

    /// <summary>Makes open File Explorer windows and the desktop read their settings again.</summary>
    private static void RefreshExplorer()
    {
        const int assocChanged = 0x08000000; // SHCNE_ASSOCCHANGED
        SHChangeNotify(assocChanged, 0, 0, 0);
    }

    /// <summary>A window that does not answer is skipped, so one frozen program cannot block the run.</summary>
    private static void BroadcastSettingChange(string area)
    {
        const nint everyWindow = 0xFFFF; // HWND_BROADCAST
        const uint settingChange = 0x001A; // WM_SETTINGCHANGE
        const uint abortIfHung = 0x0002; // SMTO_ABORTIFHUNG
        SendMessageTimeout(everyWindow, settingChange, 0, area, abortIfHung, 200, out _);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeout(
        nint window, uint message, nint wParam, string lParam, uint flags, uint timeoutMs, out nint result);

    /// <summary>510 is Windows' default Flags bitmask (SKF_AVAILABLE|HOTKEYACTIVE|CONFIRMHOTKEY|...); 506 clears
    /// just SKF_HOTKEYACTIVE (0x4), so Sticky Keys stays toggleable in Settings but the Shift x5 popup is gone.
    /// Only that bit is checked and changed, because the other flags hold the user's own Sticky Keys settings.</summary>
    public static readonly RegistryTweak StickyKeysHotkey = new(
        RegValue.Str(HKCU, @"Control Panel\Accessibility\StickyKeys", "Flags", "506", "510") with
        {
            Matches = actual => actual is string s && int.TryParse(s, out var flags) && (flags & 0x4) == 0,
            Merge = MergeStickyKeysFlags,
        });

    /// <summary>Takes SKF_HOTKEYACTIVE from <paramref name="target"/> and every other flag from the current value.</summary>
    internal static object MergeStickyKeysFlags(object? current, object target) =>
        current is string s && int.TryParse(s, out var flags)
            ? ((flags & ~0x4) | (int.Parse((string)target) & 0x4)).ToString()
            : target;

    public static void StickyKeysApply()
    {
        StickyKeysHotkey.Apply();
        SetStickyKeysHotkey(false);
    }

    public static void StickyKeysRevert()
    {
        StickyKeysHotkey.Revert();
        SetStickyKeysHotkey(true);
    }

    /// <summary>Windows reads the registry value only at sign-in, so the running session has to be told separately.</summary>
    private static void SetStickyKeysHotkey(bool enabled)
    {
        if (WroteToAnotherAccount)
        {
            return;
        }

        var size = (uint)Marshal.SizeOf<StickyKeys>();
        var keys = new StickyKeys { cbSize = size };
        var ok = SystemParametersInfo(SpiGetStickyKeys, size, ref keys, 0);
        if (ok)
        {
            keys.dwFlags = enabled ? keys.dwFlags | SkfHotkeyActive : keys.dwFlags & ~SkfHotkeyActive;
            ok = SystemParametersInfo(SpiSetStickyKeys, size, ref keys, 0);
        }
        if (!ok)
        {
            SayAfterSignIn();
        }
    }

    private const uint SpiGetStickyKeys = 0x003A;
    private const uint SpiSetStickyKeys = 0x003B;
    private const uint SkfHotkeyActive = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    private struct StickyKeys
    {
        public uint cbSize;
        public uint dwFlags;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref StickyKeys keys, uint winIni);

    /// <summary>What <see cref="ClassicRClickApply"/> writes; used for state detection and the details only.</summary>
    public static readonly RegistryTweak ClassicRClickValues = new(
        RegValue.Str(HKCU, $@"{ClassicMenuClsid}\InprocServer32", "", "", null));

    public static TweakState ClassicRClickState(IRegistryReader reader) => ClassicRClickValues.GetState(reader);

    /// <summary>Empty InprocServer32 default value under this CLSID makes Explorer use the classic context menu.</summary>
    public static void ClassicRClickApply()
    {
        new SystemRegistry().WriteValue(HKCU, $@"{ClassicMenuClsid}\InprocServer32", "", "");
        RestartExplorer();
    }

    public static void ClassicRClickRevert()
    {
        var registry = new SystemRegistry();
        registry.DeleteKey(HKCU, $@"{ClassicMenuClsid}\InprocServer32");
        registry.DeleteKey(HKCU, ClassicMenuClsid);
        RestartExplorer();
    }

    internal static void RestartExplorer()
    {
        var oldShell = ShellProcessId();
        // Without the session it would also close the desktop of other users who are signed in.
        using var self = Process.GetCurrentProcess();
        using (var kill = Process.Start(new ProcessStartInfo(SystemCommand.PathOf("taskkill.exe"), $"/f /im explorer.exe /fi \"SESSION eq {self.SessionId}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        }))
        {
            if (kill is not null && !kill.WaitForExit(15_000))
            {
                throw new NotVisibleYetException("Explorer did not close in time. Sign out and in again to see the change.");
            }
        }

        // Windows normally brings the taskbar back by itself, and starting explorer.exe on top of that opens a
        // File Explorer window. Start it only if no new shell shows up.
        for (var i = 0; i < 16; i++)
        {
            if (ShellProcessId() is var shell && shell != 0 && shell != oldShell)
            {
                return;
            }
            Thread.Sleep(250);
        }

        if (SignedInUser.Other is not null)
        {
            // Started from here it would run as the other account, with that account's desktop and files.
            throw new NotVisibleYetException("Explorer did not come back by itself. Press Ctrl+Alt+Del, sign out and sign in again.");
        }
        using var _ = Process.Start(new ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = true });
    }

    /// <summary>The process that owns the desktop of this session, or 0 while there is none.</summary>
    private static uint ShellProcessId()
    {
        GetWindowThreadProcessId(GetShellWindow(), out var processId);
        return processId;
    }

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
}
