using System.Runtime.InteropServices;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace KASPAR.Services.Tweaks;

/// <summary>What a program adds to the right-click menu of files, folders, drives or the desktop.</summary>
/// <param name="Program">The path or command line of the program behind it; empty if it is not known.</param>
/// <param name="Classes">The COM classes that draw it. Each can be blocked for one user.</param>
/// <param name="Verbs">The registry keys of a plain menu command, which have a switch of their own.</param>
internal sealed record ContextMenuItem(
    string Name, string Program, bool Shown, IReadOnlyList<string> Classes, IReadOnlyList<(RegistryHive Hive, string Path)> Verbs)
{
    /// <summary>Who made it, for the user to read.</summary>
    public string Detail { get; init; } = Program;
}

/// <summary>A Store app or another package with entries in the menu.</summary>
internal sealed record ContextMenuPackage(string Name, string Publisher, IReadOnlyList<string> Classes);

/// <summary>
/// Lists the right-click menu entries of other programs and hides or shows them. Nothing is deleted: Windows skips a class
/// that is listed under Blocked and a command with a LegacyDisable value. Entries of Windows itself, and those that only
/// appear for some file types, are not covered.
/// </summary>
internal static class ContextMenuItems
{
    internal const string Blocked = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";
    internal const string Disabled = "LegacyDisable";
    private const string ClassesKey = @"Software\Classes\";

    private static readonly RegistryHive[] Hives = [RegistryHive.CurrentUser, RegistryHive.LocalMachine];

    private static readonly string[] Places =
        ["*", "AllFilesystemObjects", "Directory", @"Directory\Background", "Folder", "Drive", "DesktopBackground"];

    /// <summary>What a double click does. Hiding these could leave folders that do not open.</summary>
    private static readonly HashSet<string> NeverOffered = new(StringComparer.OrdinalIgnoreCase) { "open", "explore", "opennewwindow", "none" };

    public static Task<IReadOnlyList<ContextMenuItem>> ListAsync() => Task.Run<IReadOnlyList<ContextMenuItem>>(() =>
        List(new SystemRegistry(), Packages(), SignedInUser.Expand, LoadResource, Environment.GetFolderPath(Environment.SpecialFolder.Windows))
            .Select(i => i.Program.Length == 0 ? i : i with { Detail = Describe(i.Program) })
            .ToList());

    public static void SetShown(ContextMenuItem item, bool shown) =>
        SetShown(new SystemRegistry(), OriginalValueStore.Default, item, shown);

    /// <summary>
    /// Also remembers how it was before, each class and command by itself: some of them may have been hidden already.
    /// </summary>
    internal static void SetShown(IRegistry registry, OriginalValueStore originals, ContextMenuItem item, bool shown)
    {
        foreach (var part in Parts(item))
        {
            SwitchMemory.Change(originals, SavedId(part), item.Name, IsShown(registry, part) ? 1 : 0, shown ? 1 : 0,
                () => SetShown(registry, part, shown));
        }
    }

    private static IEnumerable<ContextMenuItem> Parts(ContextMenuItem item) =>
        item.Classes.Select(c => item with { Classes = [c], Verbs = [] })
            .Concat(item.Verbs.Select(v => item with { Classes = [], Verbs = [v] }));

    private const string SavedClass = @"CurrentUser\ContextMenuClass\", SavedVerb = @"\ContextMenuVerb\";

    private static string SavedId(ContextMenuItem part) =>
        part.Classes.Count > 0 ? SavedClass + part.Classes[0] : part.Verbs[0].Hive + SavedVerb + part.Verbs[0].Path;

    private static bool IsShown(IRegistry registry, ContextMenuItem part) => part.Classes.Count > 0
        ? !Hives.Any(h => registry.ValueNames(h, Blocked).Any(n => ToClass(n) == part.Classes[0]))
        : registry.ReadValue(part.Verbs[0].Hive, part.Verbs[0].Path, Disabled) is null;

    /// <summary>The entries that KASPAR hid or showed and that still are. Shown is how they were before.</summary>
    internal static IReadOnlyList<ContextMenuItem> Changed(IRegistry registry, OriginalValueStore originals)
    {
        var classes = SwitchMemory.Find(originals, SavedClass)
            .Select(s => new ContextMenuItem(s.Name, "", s.Before == 1, [s.Key], []));
        var verbs = Hives.SelectMany(hive => SwitchMemory.Find(originals, hive + SavedVerb)
            .Select(s => new ContextMenuItem(s.Name, "", s.Before == 1, [], [(hive, s.Key)]))
            // Without a command the program was uninstalled.
            .Where(i => registry.ReadValue(hive, $@"{i.Verbs[0].Path}\command", "") is not null));
        return classes.Concat(verbs)
            .Where(part => IsShown(registry, part) != part.Shown)
            .GroupBy(part => (part.Name, part.Shown))
            .Select(g => new ContextMenuItem(g.Key.Name, "", g.Key.Shown,
                g.SelectMany(p => p.Classes).ToList(), g.SelectMany(p => p.Verbs).ToList()))
            .ToList();
    }

    internal static void SetShown(IRegistry registry, ContextMenuItem item, bool shown)
    {
        foreach (var id in item.Classes)
        {
            if (!shown)
            {
                registry.WriteValue(RegistryHive.CurrentUser, Blocked, id, "");
                continue;
            }
            // Another tool may have blocked it for all users, and then it would stay hidden.
            foreach (var hive in Hives)
            {
                foreach (var name in registry.ValueNames(hive, Blocked).Where(n => ToClass(n) == id))
                {
                    registry.DeleteValue(hive, Blocked, name);
                }
            }
        }
        foreach (var (hive, path) in item.Verbs)
        {
            if (shown)
            {
                registry.DeleteValue(hive, path, Disabled);
            }
            else
            {
                registry.WriteValue(hive, path, Disabled, "");
            }
        }
    }

    /// <param name="expand">Replaces variables such as %ProgramFiles%.</param>
    /// <param name="loadResource">Reads a text such as "@C:\App\app.dll,-101"; null if that does not work.</param>
    internal static IReadOnlyList<ContextMenuItem> List(
        IRegistry registry, IEnumerable<ContextMenuPackage> packages,
        Func<string, string> expand, Func<string, string?> loadResource, string windowsFolder)
    {
        var blocked = Hives.SelectMany(h => registry.ValueNames(h, Blocked)).Select(ToClass).OfType<string>().ToHashSet();
        var fromPackages = packages
            .Select(p => new ContextMenuItem(p.Name, "", !p.Classes.All(blocked.Contains), p.Classes, []) { Detail = p.Publisher })
            .ToList();
        var packaged = fromPackages.SelectMany(i => i.Classes).ToHashSet();

        return fromPackages
            .Concat(Handlers(registry, expand, windowsFolder)
                .Where(h => !packaged.Contains(h.Class))
                .GroupBy(h => h.Class)
                .Select(g => new ContextMenuItem(g.First().Name, g.First().Program, !blocked.Contains(g.Key), [g.Key], [])))
            .Concat(Verbs(registry, expand, loadResource, windowsFolder)
                // The same command is usually registered for files, folders and the background of a folder.
                .GroupBy(v => (v.Name, v.Program))
                .Select(g => new ContextMenuItem(g.Key.Name, g.Key.Program, g.Any(v => v.Shown), [], g.Select(v => (v.Hive, v.Path)).ToList())))
            .OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static IEnumerable<(string Class, string Name, string Program)> Handlers(
        IRegistry registry, Func<string, string> expand, string windowsFolder)
    {
        foreach (var (hive, key, name) in Keys(registry, @"shellex\ContextMenuHandlers"))
        {
            // The class is in the default value or is the name of the key itself.
            if ((ToClass(registry.ReadValue(hive, $@"{key}\{name}", "") as string) ?? ToClass(name)) is not { } id
                || FindProgram(registry, id, expand) is not { } program
                || IsFromWindows(program, windowsFolder))
            {
                continue;
            }
            var readable = ToClass(name) is null ? name
                : Hives.Select(h => registry.ReadValue(h, $@"{ClassesKey}CLSID\{id}", "") as string).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                    ?? program[(program.LastIndexOf('\\') + 1)..];
            yield return (id, readable.Trim(), program);
        }
    }

    /// <summary>The file with the code of a class, or null if it is not installed.</summary>
    private static string? FindProgram(IRegistry registry, string id, Func<string, string> expand)
    {
        foreach (var hive in Hives)
        {
            var server = $@"{ClassesKey}CLSID\{id}\InprocServer32";
            if (registry.ReadValue(hive, server, "") is not string { Length: > 0 } file)
            {
                continue;
            }
            file = expand(file).Trim().Trim('"');
            // For a .NET program this is only the runtime, and the program itself is noted next to it.
            return file.EndsWith("mscoree.dll", StringComparison.OrdinalIgnoreCase)
                && registry.ReadValue(hive, server, "CodeBase") is string codeBase
                && codeBase.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)
                    ? Uri.UnescapeDataString(codeBase["file:///".Length..]).Replace('/', '\\')
                    : file;
        }
        return null;
    }

    private static IEnumerable<(string Name, string Program, bool Shown, RegistryHive Hive, string Path)> Verbs(
        IRegistry registry, Func<string, string> expand, Func<string, string?> loadResource, string windowsFolder)
    {
        foreach (var (hive, key, name) in Keys(registry, "shell"))
        {
            var path = $@"{key}\{name}";
            // A command that is the default of its place is what a double click runs.
            if (NeverOffered.Contains(name)
                || name.Equals(registry.ReadValue(hive, key, "") as string, StringComparison.OrdinalIgnoreCase)
                || registry.ReadValue(hive, path, "ProgrammaticAccessOnly") is not null
                || registry.ReadValue(hive, $@"{path}\command", "") is not string command || string.IsNullOrWhiteSpace(command))
            {
                continue;
            }
            command = expand(command);
            // Windows registers its own commands for all users, so one of a single user was added by somebody else.
            if (hive == RegistryHive.LocalMachine && IsFromWindows(StartupApps.ExecutablePath(command) ?? "", windowsFolder))
            {
                continue;
            }
            var text = registry.ReadValue(hive, path, "MUIVerb") as string is { Length: > 0 } label ? label : registry.ReadValue(hive, path, "") as string;
            if (text?.StartsWith('@') == true)
            {
                text = loadResource(expand(text));
            }
            yield return (string.IsNullOrWhiteSpace(text) ? name : WithoutAccessKey(text), command,
                registry.ReadValue(hive, path, Disabled) is null, hive, path);
        }
    }

    private static IEnumerable<(RegistryHive Hive, string Key, string Name)> Keys(IRegistry registry, string below) =>
        from hive in Hives
        from place in Places
        let key = $@"{ClassesKey}{place}\{below}"
        from name in registry.SubKeyNames(hive, key)
        select (hive, key, name);

    /// <summary>A file without a folder is looked up in those of Windows.</summary>
    private static bool IsFromWindows(string file, string windowsFolder) =>
        !file.Contains('\\') || file.StartsWith(windowsFolder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase);

    /// <summary>The usual spelling of a class id, or null if the text is none.</summary>
    internal static string? ToClass(string? text) =>
        Guid.TryParseExact(text?.Trim(), "B", out var id) ? id.ToString("B").ToUpperInvariant() : null;

    /// <summary>A single &amp; marks the letter to press and is not shown, a double one stands for itself.</summary>
    internal static string WithoutAccessKey(string text) =>
        string.Join("&", text.Split("&&").Select(part => part.Replace("&", ""))).Trim();

    /// <summary>The classes an app's manifest registers for the right-click menu.</summary>
    internal static IReadOnlyList<string> ClassesIn(XDocument manifest) => manifest.Descendants()
        .Where(e => e.Name.LocalName.Contains("ContextMenu", StringComparison.Ordinal))
        .SelectMany(e => e.Descendants())
        .Select(e => ToClass(AddBraces((string?)e.Attribute("Clsid"))))
        .OfType<string>()
        .Distinct()
        .ToList();

    /// <summary>Manifests leave the braces out, the registry does not.</summary>
    private static string? AddBraces(string? id) => id is null || id.StartsWith('{') ? id : $"{{{id}}}";

    // ─── Windows ────────────────────────────────────────────────────────────

    private static List<ContextMenuPackage> Packages()
    {
        var found = new List<ContextMenuPackage>();
        // Empty stands for the account KASPAR runs as.
        foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes(SignedInUser.Other?.Sid ?? "", PackageTypes.Main))
        {
            try
            {
                var classes = ClassesIn(XDocument.Load(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml")));
                if (classes.Count > 0)
                {
                    found.Add(new ContextMenuPackage(
                        AppPackages.ReadableName(package.DisplayName, package.Id.Name), AppPackages.PublisherOf(package), classes));
                }
            }
            catch (Exception)
            {
                // Half installed or being updated, as in AppPackages.ListAsync.
            }
        }
        return found;
    }

    private static string Describe(string program) =>
        // A path alone may contain spaces and does not have to end in .exe.
        StartupApps.Describe(program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? $"\"{program}\"" : program) ?? program;

    private static string? LoadResource(string text)
    {
        var buffer = new char[512];
        return SHLoadIndirectString(text, buffer, buffer.Length, 0) == 0 ? new string(buffer).Split('\0')[0] : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, [Out] char[] buffer, int length, nint reserved);
}
