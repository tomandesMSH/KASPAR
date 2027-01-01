using System.Globalization;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>A version of Windows the way its update policies name it, for example "Windows 11" and "24H2".</summary>
internal sealed record WindowsVersion(string Product, string Release)
{
    public override string ToString() => $"{Product} {Release}".Trim();
}

/// <summary>Pauses Windows Update, and keeps Windows from moving to its next yearly version.</summary>
internal static class WindowsUpdates
{
    internal const string SettingsPath = @"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings";
    internal const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string VersionPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    // The values behind "Pause updates" in Settings. Windows keeps the two kinds of updates apart and wants all of them.
    private static readonly string[] StartNames = ["PauseFeatureUpdatesStartTime", "PauseQualityUpdatesStartTime", "PauseUpdatesStartTime"];
    private const string ExpiryName = "PauseUpdatesExpiryTime";
    private static readonly string[] EndNames = ["PauseFeatureUpdatesEndTime", "PauseQualityUpdatesEndTime", ExpiryName];

    // ─── Pause ──────────────────────────────────────────────────────────────

    /// <summary>When the pause ends, or null if updates are not paused at <paramref name="now"/>.</summary>
    public static DateTimeOffset? PausedUntil(IRegistryReader registry, DateTimeOffset now) =>
        ParseTime(registry.ReadValue(RegistryHive.LocalMachine, SettingsPath, ExpiryName) as string) is { } until && until > now
            ? until
            : null;

    public static void Pause(IRegistry registry, DateTimeOffset now, DateTimeOffset until) =>
        Write(registry, [.. StartNames.Select(n => (n, (object?)Format(now))), .. EndNames.Select(n => (n, (object?)Format(until)))]);

    public static void Resume(IRegistry registry) =>
        Write(registry, [.. StartNames.Concat(EndNames).Select(n => (n, (object?)null))]);

    private const string PauseBefore = @"UpdatePause\Before", PauseChosen = @"UpdatePause\Chosen";

    /// <summary>Also remembers until when updates were paused before KASPAR.</summary>
    public static void Pause(IRegistry registry, OriginalValueStore originals, DateTimeOffset now, DateTimeOffset until)
    {
        // A second pause must not replace what was there before the first one.
        var before = PausedByKaspar(registry, originals, now) is { } pause ? pause.Before : PausedUntil(registry, now);
        var savedBefore = new[] { PauseBefore, PauseChosen }.ToDictionary(id => id, originals.Find);
        originals.Save(new Dictionary<string, SavedValue?>
        {
            [PauseBefore] = new(null, before is { } time ? Format(time) : ""),
            [PauseChosen] = new(null, Format(until)),
        });
        try
        {
            Pause(registry, now, until);
        }
        catch (Exception)
        {
            originals.TrySave(savedBefore);
            throw;
        }
    }

    public static void Resume(IRegistry registry, OriginalValueStore originals)
    {
        Resume(registry);
        originals.Remove([PauseBefore, PauseChosen]);
    }

    /// <summary>The pause KASPAR set, and the one from before it if that is not over yet. Null if the pause is over or was changed elsewhere.</summary>
    internal static (DateTimeOffset Until, DateTimeOffset? Before)? PausedByKaspar(
        IRegistryReader registry, OriginalValueStore originals, DateTimeOffset now) =>
        originals.Find(PauseChosen)?.Text is { } chosen && PausedUntil(registry, now) is { } until && Format(until) == chosen
            ? (until, ParseTime(originals.Find(PauseBefore)?.Text) is { } before && before > now ? before : null)
            : null;

    /// <summary>Goes back to the pause from before KASPAR, or to none.</summary>
    internal static void UndoPause(IRegistry registry, OriginalValueStore originals, DateTimeOffset now)
    {
        if (PausedByKaspar(registry, originals, now) is { Before: { } before })
        {
            Pause(registry, now, before);
            originals.Remove([PauseBefore, PauseChosen]);
        }
        else
        {
            Resume(registry, originals);
        }
    }

    /// <summary>The day in the time zone of the PC, to show it to the user.</summary>
    public static string DayOf(DateTimeOffset time) => time.ToLocalTime().ToString("d MMMM yyyy");

    private static DateTimeOffset? ParseTime(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : null;

    private static string Format(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>All or nothing: half of the values would pause only some updates. Null deletes a value.</summary>
    private static void Write(IRegistry registry, IReadOnlyList<(string Name, object? Value)> values)
    {
        var before = values.Select(v => (v.Name, registry.ReadValue(RegistryHive.LocalMachine, SettingsPath, v.Name))).ToList();
        var written = 0;
        try
        {
            foreach (var (name, value) in values)
            {
                Set(registry, name, value);
                written++;
            }
        }
        catch (Exception)
        {
            foreach (var (name, value) in before.Take(written))
            {
                try
                {
                    Set(registry, name, value);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // The reason the change failed matters more.
                }
            }
            throw;
        }
    }

    private static void Set(IRegistry registry, string name, object? value)
    {
        if (value is null)
        {
            registry.DeleteValue(RegistryHive.LocalMachine, SettingsPath, name);
        }
        else
        {
            registry.WriteValue(RegistryHive.LocalMachine, SettingsPath, name, value);
        }
    }

    // ─── Version ────────────────────────────────────────────────────────────

    /// <summary>The version that is installed, or null on a Windows 10 from before 20H2, which does not name it this way.</summary>
    public static WindowsVersion? Installed(IRegistryReader registry, int build) =>
        registry.ReadValue(RegistryHive.LocalMachine, VersionPath, "DisplayVersion") is string { Length: > 0 } release
            ? new WindowsVersion(build >= WindowsBuild.Windows11 ? "Windows 11" : "Windows 10", release)
            : null;

    /// <summary>
    /// The version Windows has to stay on, or null if it may move on. The product is empty if the policy does not name one.
    /// It is not always the installed one: the policy also stays when Windows is upgraded by hand.
    /// </summary>
    public static WindowsVersion? Locked(IRegistryReader registry) =>
        registry.ReadValue(RegistryHive.LocalMachine, PolicyPath, "TargetReleaseVersion") is 1
        && registry.ReadValue(RegistryHive.LocalMachine, PolicyPath, "TargetReleaseVersionInfo") is string { Length: > 0 } release
            ? new WindowsVersion(registry.ReadValue(RegistryHive.LocalMachine, PolicyPath, "ProductVersion") as string ?? "", release)
            : null;

    /// <summary>Whether the policy means this version. Windows 10 and 11 both have a 22H2, so the release is not enough.</summary>
    public static bool IsFor(WindowsVersion locked, WindowsVersion? installed) =>
        locked.Release == installed?.Release && (locked.Product.Length == 0 || locked.Product == installed.Product);

    /// <summary>The policy "Select the target Feature Update version".</summary>
    private static RegistryTweak VersionLock(WindowsVersion version) => new(
        RegValue.Dword(RegistryHive.LocalMachine, PolicyPath, "TargetReleaseVersion", 1, null),
        RegValue.Str(RegistryHive.LocalMachine, PolicyPath, "TargetReleaseVersionInfo", version.Release, null),
        RegValue.Str(RegistryHive.LocalMachine, PolicyPath, "ProductVersion", version.Product, null));

    public static void Lock(WindowsVersion version, IRegistry registry, OriginalValueStore originals)
    {
        // An earlier lock of KASPAR on another version is not the user's own setting, so it must not be saved as that.
        if (HasLocked(originals))
        {
            VersionLock(version).Revert(registry, originals);
        }
        VersionLock(version).Apply(registry, originals);
    }

    private static bool HasLocked(OriginalValueStore originals) =>
        originals.Find($@"{RegistryHive.LocalMachine}\{PolicyPath}\TargetReleaseVersion") is not null;

    /// <summary>The same as <see cref="Locked"/>, but null for a policy that KASPAR did not set.</summary>
    public static WindowsVersion? LockedByKaspar(IRegistryReader registry, OriginalValueStore originals) =>
        HasLocked(originals) ? Locked(registry) : null;

    /// <param name="version">From <see cref="Locked"/>, so that a policy KASPAR did not set is removed too.</param>
    public static void Unlock(WindowsVersion version, IRegistry registry, OriginalValueStore originals) =>
        VersionLock(version).Revert(registry, originals);
}
