using System.Diagnostics;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>One program that starts when the user signs in.</summary>
/// <param name="Command">The command line from the registry, the path of the file in the Startup folder, or the id of a packaged app.</param>
/// <param name="ApprovalKey">The key where Windows notes under <paramref name="ApprovalName"/> whether the entry is turned off.</param>
internal sealed record StartupApp(
    string Name, string Command, bool Enabled, RegistryHive Hive, string ApprovalKey, string ApprovalName)
{
    /// <summary>Who made a packaged app, or empty if Windows does not tell; null for all other programs.</summary>
    public string? PackagePublisher { get; init; }

    /// <summary>Where a scheduled task is in the Task Scheduler, such as \Folder\Name; null for all other programs. A task has no approval key.</summary>
    public string? TaskPath { get; init; }
}

/// <summary>
/// Lists the programs that start with Windows and turns them on or off the way Task Manager does: the entry itself stays,
/// only a note under StartupApproved changes. Packaged apps, such as those from the Store, have a number of their own instead,
/// and scheduled tasks a switch in the Task Scheduler; see <see cref="StartupTasks"/>.
/// </summary>
internal static class StartupApps
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    private const string PackagedApps = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    /// <summary>What Windows stores for a packaged app, the numbers of StartupTaskState. A policy uses 3 and 4.</summary>
    private const int Off = 0, OffByUser = 1, On = 2;

    public static IReadOnlyList<StartupApp> List() => List(
        new SystemRegistry(),
        SignedInUser.StartupFolder(),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
        AppPackages.FindByFamily,
        StartupTasks.List());

    /// <param name="findPackage">Name and publisher of the packaged app with this family name, or null if it is not installed.</param>
    internal static IReadOnlyList<StartupApp> List(
        IRegistry registry, string userFolder, string commonFolder, Func<string, (string Name, string Publisher)?> findPackage,
        IEnumerable<StartupApp> tasks) =>
        FromKey(registry, RegistryHive.CurrentUser, RunKey, "Run")
            .Concat(FromKey(registry, RegistryHive.LocalMachine, RunKey, "Run"))
            .Concat(FromKey(registry, RegistryHive.LocalMachine, RunKey32, "Run32"))
            .Concat(FromFolder(registry, RegistryHive.CurrentUser, userFolder))
            .Concat(FromFolder(registry, RegistryHive.LocalMachine, commonFolder))
            .Concat(FromPackages(registry, findPackage))
            .Concat(tasks)
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>The program that the user's own Run key lists under this name, or null.</summary>
    internal static StartupApp? FindInUserRun(IRegistry registry, string name) =>
        FromKey(registry, RegistryHive.CurrentUser, RunKey, "Run").FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static void SetEnabled(StartupApp app, bool enabled) =>
        SetEnabled(app, enabled, new SystemRegistry(), OriginalValueStore.Default, StartupTasks.Run);

    /// <summary>Also remembers how it was before.</summary>
    internal static void SetEnabled(
        StartupApp app, bool enabled, IRegistry registry, OriginalValueStore originals, PcBackup.Runner run) =>
        SwitchMemory.Change(originals, SavedId(app), app.Name, app.Enabled ? 1 : 0, enabled ? 1 : 0, () =>
        {
            if (app.TaskPath is { } task)
            {
                StartupTasks.SetEnabled(task, enabled, run);
            }
            else
            {
                SetEnabled(registry, app, enabled);
            }
        });

    private static string SavedId(StartupApp app) => $@"{app.Hive}\{SavedPrefix}{app.TaskPath ?? $@"{app.ApprovalKey}\{app.ApprovalName}"}";

    private const string SavedPrefix = @"StartupApp\";

    /// <summary>The programs that KASPAR turned on or off, that still are and that still exist.</summary>
    /// <param name="list">Takes a moment, so it is only asked if there is something to look for.</param>
    internal static IReadOnlyList<StartupApp> Changed(OriginalValueStore originals, Func<IReadOnlyList<StartupApp>> list)
    {
        RegistryHive[] hives = [RegistryHive.CurrentUser, RegistryHive.LocalMachine];
        return hives.All(h => originals.Ids($@"{h}\{SavedPrefix}").Count == 0)
            ? []
            : list().Where(a => originals.Find(SavedId(a))?.Number is { } before && before != (a.Enabled ? 1 : 0)).ToList();
    }

    /// <summary>Writes 12 bytes: the state, and for a program that is off also the time it was turned off.</summary>
    internal static void SetEnabled(IRegistry registry, StartupApp app, bool enabled)
    {
        if (app.PackagePublisher is not null)
        {
            // Off by the user and not just off, because then the app cannot turn itself on again.
            registry.WriteValue(app.Hive, app.ApprovalKey, app.ApprovalName, enabled ? On : OffByUser);
            return;
        }

        var data = new byte[12];
        data[0] = (byte)(enabled ? 2 : 3);
        if (!enabled)
        {
            BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        }
        registry.WriteValue(app.Hive, app.ApprovalKey, app.ApprovalName, data);
    }

    /// <summary>Who made the program, or a hint that it is gone; null if there is nothing to say.</summary>
    public static string? Describe(StartupApp app) => app.PackagePublisher switch
    {
        null when app.TaskPath is not null => $"Scheduled task - {Describe(app.Command) ?? app.Command}",
        null => Describe(app.Command),
        "" => "Store app",
        var publisher => $"Store app - {publisher}",
    };

    internal static string? Describe(string command)
    {
        // Reading from a network path could block the window for a long time.
        if (ExecutablePath(SignedInUser.Expand(command)) is not { } path || path.StartsWith(@"\\") || !Path.IsPathFullyQualified(path))
        {
            return null;
        }
        if (!File.Exists(path))
        {
            return "The program no longer exists";
        }
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            string?[] parts = [info.FileDescription?.Trim(), info.CompanyName?.Trim()];
            var text = string.Join(" - ", parts.Where(p => !string.IsNullOrEmpty(p)).Distinct());
            return text.Length == 0 ? null : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The program in a command line such as "C:\App\app.exe" /background, or null if it cannot be told. Variables have to be replaced before.</summary>
    internal static string? ExecutablePath(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }

        // Without quotes the path may contain spaces, so it ends at the first .exe that ends a word.
        for (var i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); i >= 0;
             i = command.IndexOf(".exe", i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + ".exe".Length;
            if (end == command.Length || char.IsWhiteSpace(command[end]))
            {
                return command[..end];
            }
        }
        return null;
    }

    private static IEnumerable<StartupApp> FromKey(IRegistry registry, RegistryHive hive, string path, string approval)
    {
        foreach (var name in registry.ValueNames(hive, path))
        {
            // Windows skips entries without a command too.
            if (name.Length > 0 && registry.ReadValue(hive, path, name) is string command && !string.IsNullOrWhiteSpace(command))
            {
                yield return Create(registry, name, command, hive, approval, name);
            }
        }
    }

    private static IEnumerable<StartupApp> FromFolder(IRegistry registry, RegistryHive hive, string folder)
    {
        // Empty if Windows does not know the folder, for example for an account without a profile.
        if (!Directory.Exists(folder))
        {
            yield break;
        }
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (!file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                yield return Create(registry, Path.GetFileNameWithoutExtension(file.Name), file.FullName, hive, "StartupFolder", file.Name);
            }
        }
    }

    /// <summary>Each app has a key with its family name, and below it one for everything it can start at sign-in.</summary>
    private static IEnumerable<StartupApp> FromPackages(
        IRegistry registry, Func<string, (string Name, string Publisher)?> findPackage)
    {
        const RegistryHive hive = RegistryHive.CurrentUser;
        foreach (var family in registry.SubKeyNames(hive, PackagedApps))
        {
            var tasks = PackageTasks(registry, hive, family);
            // The keys can outlive the app. Asked last, because Windows takes a while to answer.
            if (tasks.Count == 0 || findPackage(family) is not { } package)
            {
                continue;
            }
            foreach (var (id, state) in tasks)
            {
                yield return new StartupApp(
                    tasks.Count == 1 ? package.Name : $"{package.Name} ({id})", $@"{family}\{id}", state is On,
                    hive, $@"{PackagedApps}\{family}\{id}", "State")
                {
                    PackagePublisher = package.Publisher,
                };
            }
        }
    }

    private static List<(string Id, object? State)> PackageTasks(IRegistry registry, RegistryHive hive, string family)
    {
        try
        {
            // Other keys below the app have no such number. What a policy decides cannot be changed here, so it is left out.
            return registry.SubKeyNames(hive, $@"{PackagedApps}\{family}")
                .Select(id => (Id: id, State: registry.ReadValue(hive, $@"{PackagedApps}\{family}\{id}", "State")))
                .Where(t => t.State is Off or OffByUser or On)
                .ToList();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return []; // one app that cannot be read should not hide all the others
        }
    }

    private static StartupApp Create(
        IRegistry registry, string name, string command, RegistryHive hive, string approval, string approvalName)
    {
        // An odd first byte means off. Entries nobody ever switched have no note and are on.
        var off = registry.ReadValue(hive, Approved + approval, approvalName) is byte[] { Length: > 0 } data && (data[0] & 1) == 1;
        return new StartupApp(name, command, !off, hive, Approved + approval, approvalName);
    }
}
