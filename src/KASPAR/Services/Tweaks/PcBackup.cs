using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using KASPAR.Models;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>One thing the backup tool can save or put back.</summary>
/// <param name="Suggested">Ticked from the start.</param>
/// <param name="Run">
/// Gets the folder of the backup and something that shows a line of progress. Returns what it did, throws if it did not work.
/// </param>
internal sealed record BackupPart(string Name, string Description, bool Suggested, Func<string, Action<string>, BackupOutcome> Run);

internal sealed record BackupOutcome(string Message, bool NeedsRestart = false);

/// <summary>
/// Saves what is tedious to find again after installing Windows anew, and puts drivers, Wi-Fi networks and programs back.
/// Everything is a plain file that Windows can also read without KASPAR.
/// </summary>
internal static partial class PcBackup
{
    /// <summary>Runs a command line tool of Windows and returns its exit code.</summary>
    internal delegate int Runner(string tool, string arguments);

    private const string FolderName = "KASPAR backup";
    private const string DriversFolder = "Drivers";
    private const string WifiFolder = "Wi-Fi";
    private const string ProgramsFile = "Programs.txt";
    private const string WingetFile = "winget.json";
    private const string RecoveryKeysFile = "BitLocker recovery keys.txt";
    private const string ProfileFile = "kaspar-profile.json";

    // Exit codes of pnputil.exe.
    private const int NothingToDo = 259; // ERROR_NO_MORE_ITEMS
    private const int RestartRequired = 3010;
    private const int RestartStarted = 1641;

    private static int RunTool(string tool, string arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(30));

    /// <summary>What a new backup can hold.</summary>
    public static IReadOnlyList<BackupPart> ToSave(IRegistry registry) =>
    [
        new("Drivers", "All drivers that did not come with Windows. Can take a few minutes and some gigabytes", true,
            (folder, _) => SaveDrivers(folder, RunTool)),
        new("List of programs", "Restore can install the ones again that winget knows. The programs themselves are not saved", true,
            (folder, _) => SavePrograms(folder, registry, StoreApps, file => Winget.Export(file, Winget.FindTool(), RunTool).Count)),
        new("KASPAR tweaks", "The tweaks that are on now, for Import profile", true,
            (folder, _) => SaveProfile(folder, registry)),
        new("Wi-Fi networks and passwords", "Not encrypted: anyone who can open the folder can read the passwords", false,
            (folder, _) => SaveWifi(folder, RunTool)),
        new("BitLocker recovery keys", "Open encrypted drives if Windows asks for a key. Anyone who can open the folder can read them", false,
            (folder, _) => SaveRecoveryKeys(folder, Drives.Read().Volumes)),
    ];

    /// <summary>What can be put back from this folder; none if it is not a backup.</summary>
    public static IReadOnlyList<BackupPart> ToRestore(string folder)
    {
        var parts = new List<BackupPart>();
        if (HasFiles(Path.Combine(folder, DriversFolder), "*.inf"))
        {
            parts.Add(new("Drivers", "Windows only uses those that fit this PC and are better than what it has", true,
                (f, _) => RestoreDrivers(f, RunTool)));
        }
        if (HasFiles(Path.Combine(folder, WifiFolder), "*.xml"))
        {
            parts.Add(new("Wi-Fi networks and passwords", "Replaces saved networks of the same name", true,
                (f, _) => RestoreWifi(f, RunTool)));
        }
        // After Wi-Fi, because it needs the internet.
        if (Winget.Read(Path.Combine(folder, WingetFile)) is { Count: > 0 } programs)
        {
            parts.Add(new("Programs", $"Downloads and installs the newest version of {programs.Count} program(s) with winget. Can take a long time", false,
                (_, log) => Winget.Install(programs, Winget.FindTool(), RunTool, log)));
        }
        return parts;
    }

    // ─── Folders ────────────────────────────────────────────────────────────

    /// <summary>A folder that does not exist yet, so a backup never mixes with an earlier one.</summary>
    internal static string NewFolder(string parent, DateTime now)
    {
        var name = $"{FolderName} {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        var folder = Path.Combine(parent, name);
        for (var i = 2; Directory.Exists(folder); i++)
        {
            folder = Path.Combine(parent, $"{name} ({i})");
        }
        return folder;
    }

    /// <summary>
    /// The backup the user means: the folder itself, or else the newest one directly inside it. Null if there is none.
    /// </summary>
    internal static string? Find(string folder)
    {
        try
        {
            if (ToRestore(folder).Count > 0)
            {
                return folder;
            }
            return !Directory.Exists(folder) ? null : new DirectoryInfo(folder).EnumerateDirectories(FolderName + "*")
                .OrderByDescending(d => Age(d.Name))
                .ThenByDescending(d => d.CreationTimeUtc)
                .Select(d => d.FullName)
                .FirstOrDefault(f => ToRestore(f).Count > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The day in the name of a backup, and its number on that day. The times of the folder say nothing: they are new after
    /// it was copied to a USB stick. A name the user changed counts as the oldest.
    /// </summary>
    private static (string Day, int Number) Age(string name) =>
        NameOfBackup().Match(name) is { Success: true } match
            ? (match.Groups[1].Value, int.TryParse(match.Groups[2].Value, out var number) ? number : 1)
            : ("", 0);

    [GeneratedRegex($@"^{FolderName} ([0-9]{{4}}-[0-9]{{2}}-[0-9]{{2}})(?: \(([0-9]+)\))?$")]
    private static partial Regex NameOfBackup();

    /// <summary>Installing Windows again usually erases this drive.</summary>
    public static bool IsOnWindowsDrive(string folder) => string.Equals(
        Path.GetPathRoot(folder), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);

    private static bool HasFiles(string folder, string pattern) => Count(folder, pattern) > 0;

    private static int Count(string folder, string pattern) =>
        Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern, SearchOption.AllDirectories).Count() : 0;

    // ─── Drivers ────────────────────────────────────────────────────────────

    internal static BackupOutcome SaveDrivers(string folder, Runner run)
    {
        var target = Directory.CreateDirectory(Path.Combine(folder, DriversFolder)).FullName;
        var code = run("pnputil.exe", $"/export-driver * \"{target}\"");
        var saved = Count(target, "*.inf");
        if (code != 0 && !(code == NothingToDo && saved == 0))
        {
            throw new InvalidOperationException($"Windows could not save all drivers (error {code}), {saved} were saved");
        }
        if (saved == 0)
        {
            Directory.Delete(target, recursive: true);
            return new BackupOutcome("this PC only uses drivers that come with Windows");
        }
        return new BackupOutcome($"{saved} driver(s) saved");
    }

    internal static BackupOutcome RestoreDrivers(string folder, Runner run)
    {
        // Windows checks the signature of each driver itself.
        var code = run("pnputil.exe", $"/add-driver \"{Path.Combine(folder, DriversFolder, "*.inf")}\" /subdirs /install");
        return code switch
        {
            0 => new BackupOutcome("drivers added"),
            NothingToDo => new BackupOutcome("this PC already has the best drivers"),
            RestartRequired or RestartStarted => new BackupOutcome("drivers added", NeedsRestart: true),
            _ => throw new InvalidOperationException($"Windows did not accept all drivers (error {code})"),
        };
    }

    // ─── Wi-Fi ──────────────────────────────────────────────────────────────

    internal static BackupOutcome SaveWifi(string folder, Runner run)
    {
        var target = Directory.CreateDirectory(Path.Combine(folder, WifiFolder)).FullName;
        var code = run("netsh.exe", $"wlan export profile key=clear folder=\"{target}\"");
        var saved = Count(target, "*.xml");
        if (saved == 0)
        {
            Directory.Delete(target, recursive: true);
            // Also an error on a PC without Wi-Fi, and the exit code does not tell the two apart.
            throw new InvalidOperationException("Windows found no saved Wi-Fi networks");
        }
        return code == 0
            ? new BackupOutcome($"{saved} Wi-Fi network(s) saved")
            : throw new InvalidOperationException($"Windows could not save all Wi-Fi networks (error {code}), {saved} were saved");
    }

    internal static BackupOutcome RestoreWifi(string folder, Runner run)
    {
        var files = Directory.GetFiles(Path.Combine(folder, WifiFolder), "*.xml", SearchOption.AllDirectories);
        var added = files.Count(f => run("netsh.exe", $"wlan add profile filename=\"{f}\" user=all") == 0);
        return added == files.Length
            ? new BackupOutcome($"{added} Wi-Fi network(s) added")
            : throw new InvalidOperationException($"{added} of {files.Length} Wi-Fi networks were added. Is Wi-Fi turned on?");
    }

    // ─── BitLocker ──────────────────────────────────────────────────────────

    /// <summary>Not for Restore: Windows asks for a key itself, and the user types it in.</summary>
    internal static BackupOutcome SaveRecoveryKeys(string folder, IReadOnlyList<EncryptedVolume>? volumes)
    {
        if (volumes is null)
        {
            throw new InvalidOperationException("Windows did not say whether the drives are encrypted");
        }
        if (Drives.KeysToText(volumes, DateTime.Now) is { } text)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, RecoveryKeysFile), text);
        }
        var saved = volumes.Sum(v => v.UsableKeys.Count);
        // Somebody who relies on this file has to know which drive it does not open.
        var missing = volumes.Where(v => v.NeedsKey && v.UsableKeys.Count == 0)
            .Select(v => $"{v.Name} {(v.IsLocked ? "is locked" : "has no recovery key")}").ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"{string.Join(", ", missing)}; {saved} recovery key(s) were saved");
        }
        return new BackupOutcome(saved == 0 ? "no drive needs a recovery key" : $"{saved} recovery key(s) saved");
    }

    // ─── Lists ──────────────────────────────────────────────────────────────

    private static BackupOutcome SaveProfile(string folder, IRegistryReader registry)
    {
        var profile = TweakProfile.FromCurrentState(ScriptCatalog.Categories.SelectMany(c => c.Scripts), registry);
        if (profile.Tweaks!.Count == 0)
        {
            return new BackupOutcome("no KASPAR tweaks are on");
        }
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ProfileFile), profile.ToJson());
        return new BackupOutcome($"{profile.Tweaks.Count} tweak(s) saved");
    }

    /// <param name="saveForWinget">Writes the file for <see cref="Winget.Install"/> and returns how many programs are in it.</param>
    internal static BackupOutcome SavePrograms(
        string folder, IRegistry registry, Func<IReadOnlyList<string>> storeApps, Func<string, int> saveForWinget)
    {
        var programs = Programs(registry);
        IReadOnlyList<string> apps;
        string? problem = null;
        try
        {
            apps = storeApps();
        }
        catch (Exception ex)
        {
            // The programs are the more important half.
            apps = [];
            problem = $"Could not be read: {ex.Message}";
        }

        var text = new StringBuilder().AppendLine("Programs").AppendLine("--------");
        foreach (var program in programs)
        {
            text.AppendLine(program);
        }
        text.AppendLine().AppendLine("Apps from the Microsoft Store or that came with Windows")
            .AppendLine("-------------------------------------------------------");
        foreach (var app in problem is null ? apps : [problem])
        {
            text.AppendLine(app);
        }
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ProgramsFile), text.ToString());
        var listed = $"{programs.Count + apps.Count} program(s) listed";
        try
        {
            return new BackupOutcome($"{listed}, Restore can install {saveForWinget(Path.Combine(folder, WingetFile))} again");
        }
        catch (Exception ex)
        {
            // The list to read is saved, and older versions of Windows come without winget.
            return new BackupOutcome($"{listed}, but Restore cannot install them again ({ex.Message})");
        }
    }

    /// <summary>The programs that Settings lists too, each with its version.</summary>
    internal static IReadOnlyList<string> Programs(IRegistry registry)
    {
        const string uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall";
        (RegistryHive Hive, string Path)[] lists =
        [
            (RegistryHive.LocalMachine, $@"SOFTWARE\{uninstall}"),
            (RegistryHive.LocalMachine, $@"SOFTWARE\WOW6432Node\{uninstall}"), // 32-bit programs
            (RegistryHive.CurrentUser, $@"Software\{uninstall}"),
        ];
        var found = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var (hive, path) in lists)
        {
            foreach (var key in registry.SubKeyNames(hive, path))
            {
                string? Text(string name) => (registry.ReadValue(hive, $@"{path}\{key}", name) as string)?.Trim();

                // Parts and updates of other programs; Windows hides them as well.
                var isHidden = registry.ReadValue(hive, $@"{path}\{key}", "SystemComponent") is 1
                    || Text("ParentKeyName") is { Length: > 0 };
                if (isHidden || Text("DisplayName") is not { Length: > 0 } name)
                {
                    continue;
                }
                var version = Text("DisplayVersion");
                found.Add(string.IsNullOrEmpty(version) || name.Contains(version) ? name : $"{name} ({version})");
            }
        }
        return found.ToList();
    }

    private static IReadOnlyList<string> StoreApps() =>
        // Without the SID, Windows would list those of the account KASPAR runs as.
        SignedInUser.Other is { Sid: null } other
            ? throw new InvalidOperationException($"KASPAR cannot look up the account {other.Name}.")
            : AppPackages.ListAsync().GetAwaiter().GetResult()
                .Select(a => a.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
}
