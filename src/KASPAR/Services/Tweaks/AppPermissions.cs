using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>One switch of a permission: for all apps, for all desktop programs or for a single packaged app.</summary>
/// <param name="Key">The key of the user whose "Value" is Allow or Deny.</param>
/// <param name="LastUsed">When this app last used the permission, if Windows noted it.</param>
internal sealed record PermissionSwitch(string Name, bool Allowed, string Key, LastUse? LastUsed = null);

/// <param name="Stopped">Null while the app is still using the permission.</param>
internal sealed record LastUse(DateTimeOffset Started, DateTimeOffset? Stopped)
{
    public DateTimeOffset Time => Stopped ?? Started;
}

/// <summary>A desktop program that has used a permission. Windows has only one switch for all of them together.</summary>
internal sealed record PermissionProgram(string Name, string Path, LastUse LastUsed);

/// <summary>Why the switches of a permission would do nothing.</summary>
internal enum PermissionLock
{
    None,
    /// <summary>A policy of an organization, or of another tweaking program, decides.</summary>
    Policy,
    /// <summary>An administrator turned the permission off for everybody on this PC.</summary>
    OffForPc,
}

/// <param name="DesktopPrograms">Null if this version of Windows has no such switch.</param>
internal sealed record AppPermission(
    string Name, string SettingsPage, PermissionLock Lock, PermissionSwitch AllApps, PermissionSwitch? DesktopPrograms,
    IReadOnlyList<PermissionSwitch> Apps, IReadOnlyList<PermissionProgram> Programs);

/// <summary>
/// Lists who may use the camera, the microphone and the location, and changes it with the same values as the privacy pages
/// of Windows Settings.
/// </summary>
internal static class AppPermissions
{
    internal const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    internal const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\AppPrivacy";
    private const string NonPackaged = "NonPackaged";
    private const string Allow = "Allow", Deny = "Deny";

    /// <summary>Windows 10 version 1903, the first one with a switch for desktop programs.</summary>
    private const int DesktopSwitchBuild = 18362;

    private static readonly (string Name, string Id, string Policy, string SettingsPage)[] Known =
    [
        ("Camera", "webcam", "LetAppsAccessCamera", "ms-settings:privacy-webcam"),
        ("Microphone", "microphone", "LetAppsAccessMicrophone", "ms-settings:privacy-microphone"),
        ("Location", "location", "LetAppsAccessLocation", "ms-settings:privacy-location"),
    ];

    public static IReadOnlyList<AppPermission> List() => List(new SystemRegistry(), AppPackages.FindByFamily, WindowsBuild.Number);

    /// <param name="findPackage">Name and publisher of the packaged app with this family name, or null if it is not installed.</param>
    internal static IReadOnlyList<AppPermission> List(
        IRegistry registry, Func<string, (string Name, string Publisher)?> findPackage, int build) =>
        Known.Select(p =>
        {
            var key = $@"{ConsentStore}\{p.Id}";
            return new AppPermission(
                p.Name, p.SettingsPage, FindLock(registry, key, p.Policy),
                new PermissionSwitch("All apps", IsAllowed(registry, key), key),
                build >= DesktopSwitchBuild
                    ? new PermissionSwitch("Desktop programs", IsAllowed(registry, $@"{key}\{NonPackaged}"), $@"{key}\{NonPackaged}")
                    : null,
                Apps(registry, key, findPackage),
                Programs(registry, $@"{key}\{NonPackaged}"));
        }).ToList();

    public static void SetAllowed(PermissionSwitch item, bool allowed) => SetAllowed(new SystemRegistry(), item, allowed);

    internal static void SetAllowed(IRegistry registry, PermissionSwitch item, bool allowed) =>
        registry.WriteValue(RegistryHive.CurrentUser, item.Key, "Value", allowed ? Allow : Deny);

    /// <summary>Nobody ever touched a switch without a value, and those are on.</summary>
    private static bool IsAllowed(IRegistry registry, string key) =>
        registry.ReadValue(RegistryHive.CurrentUser, key, "Value") is not Deny;

    private static PermissionLock FindLock(IRegistry registry, string key, string policy) =>
        // 0 leaves the choice to the user, 1 allows and 2 denies.
        registry.ReadValue(RegistryHive.LocalMachine, PolicyPath, policy) is 1 or 2 ? PermissionLock.Policy
        : registry.ReadValue(RegistryHive.LocalMachine, key, "Value") is Deny ? PermissionLock.OffForPc
        : PermissionLock.None;

    private static List<PermissionSwitch> Apps(
        IRegistry registry, string key, Func<string, (string Name, string Publisher)?> findPackage)
    {
        var apps = new List<PermissionSwitch>();
        foreach (var family in registry.SubKeyNames(RegistryHive.CurrentUser, key).Where(n => n != NonPackaged))
        {
            var appKey = $@"{key}\{family}";
            // The third value is Prompt: the app has not asked yet, so it has no access.
            if (TryRead(() => registry.ReadValue(RegistryHive.CurrentUser, appKey, "Value") as string) is { } value
                // The keys can outlive the app. Asked last, because Windows takes a while to answer.
                && findPackage(family) is { } package)
            {
                apps.Add(new PermissionSwitch(package.Name, value == Allow, appKey, ReadLastUse(registry, appKey)));
            }
        }
        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The key of a desktop program is its path with # in place of \.</summary>
    private static List<PermissionProgram> Programs(IRegistry registry, string key) =>
        registry.SubKeyNames(RegistryHive.CurrentUser, key)
            .Select(name => (Path: name.Replace('#', '\\'), Use: ReadLastUse(registry, $@"{key}\{name}")))
            .Where(p => p.Use is not null)
            .Select(p => new PermissionProgram(ProgramName(p.Path), p.Path, p.Use!))
            .OrderByDescending(p => p.LastUsed.Stopped is null)
            .ThenByDescending(p => p.LastUsed.Time)
            .ToList();

    private static string ProgramName(string path)
    {
        var file = path[(path.LastIndexOf('\\') + 1)..];
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? file[..^".exe".Length] : file;
    }

    /// <summary>Null if the app never used the permission. The stop time is 0 for as long as it does.</summary>
    private static LastUse? ReadLastUse(IRegistry registry, string key) => TryRead(() =>
        ReadTime(registry, key, "LastUsedTimeStart") is { } start
            ? new LastUse(start, ReadTime(registry, key, "LastUsedTimeStop"))
            : null);

    private static DateTimeOffset? ReadTime(IRegistry registry, string key, string name) =>
        // The upper limit is the last moment .NET knows; a damaged value must not stop the tool from opening.
        registry.ReadValue(RegistryHive.CurrentUser, key, name) is long and > 0 and var time
        && time <= DateTimeOffset.MaxValue.ToFileTime()
            ? DateTimeOffset.FromFileTime(time)
            : null;

    /// <summary>One app that cannot be read should not hide all the others.</summary>
    private static T? TryRead<T>(Func<T?> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }
}
