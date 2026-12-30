using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// Lists the scheduled tasks that start a program with Windows or at sign-in, and turns them on or off like the
/// Task Scheduler does. Read from the files of the tasks, because what schtasks.exe prints depends on the language of Windows.
/// </summary>
internal static partial class StartupTasks
{
    public static IEnumerable<StartupApp> List() => List(SystemCommand.PathOf("Tasks"), IsOtherUser);

    /// <param name="folder">Where Windows keeps one XML file for each task, in the same folders as in the Task Scheduler.</param>
    /// <param name="isOtherUser">Whether a name or SID belongs to somebody else than the user whose programs are listed.</param>
    internal static IEnumerable<StartupApp> List(string folder, Func<string, bool> isOtherUser)
    {
        if (!Directory.Exists(folder))
        {
            yield break;
        }
        // Folders that cannot be opened are skipped.
        var everything = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var file in Directory.EnumerateFiles(folder, "*", everything))
        {
            var path = @"\" + Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '\\');
            // The tasks of Windows itself. Turning them off can break updates and other parts of Windows.
            if (!path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase) && Read(file, path, isOtherUser) is { } app)
            {
                yield return app;
            }
        }
    }

    /// <summary>Null if the task does not start a program with Windows, or cannot be read.</summary>
    private static StartupApp? Read(string file, string path, Func<string, bool> isOtherUser)
    {
        XElement? task;
        try
        {
            task = XDocument.Load(file).Root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null; // one task that cannot be read should not hide all the others
        }
        if (task is null)
        {
            return null;
        }

        var ns = task.Name.Namespace;
        // A trigger can be off by itself, and then the switch of the task would do nothing for the start.
        var starts = task.Element(ns + "Triggers")?.Elements().Any(t => IsOn(t)
            && (t.Name == ns + "BootTrigger"
                || (t.Name == ns + "LogonTrigger" && !(Text(t, "UserId") is { Length: > 0 } user && isOtherUser(user))))) ?? false;
        var program = task.Element(ns + "Actions")?.Elements(ns + "Exec").FirstOrDefault();
        if (!starts || program is null || Text(program, "Command") is not { Length: > 0 } command)
        {
            return null;
        }

        // The task keeps the program and its arguments apart, so a path with spaces needs no quotes there.
        if (command.Contains(' ') && !command.StartsWith('"'))
        {
            command = $"\"{command}\"";
        }
        var settings = task.Element(ns + "Settings");
        return new StartupApp(
            DisplayName(path), $"{command} {Text(program, "Arguments")}".TrimEnd(), settings is null || IsOn(settings),
            RegistryHive.LocalMachine, "", "")
        {
            TaskPath = path,
        };
    }

    public static void SetEnabled(string taskPath, bool enabled) =>
        SetEnabled(taskPath, enabled, (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromSeconds(30)));

    internal static void SetEnabled(string taskPath, bool enabled, PcBackup.Runner run)
    {
        var code = run("schtasks.exe", $"/change /tn \"{taskPath}\" {(enabled ? "/enable" : "/disable")}");
        if (code != 0)
        {
            throw new InvalidOperationException($"Windows did not change the scheduled task (error {code}).");
        }
    }

    /// <summary>The last part of the path, without the id of a user or a random one that some programs add.</summary>
    internal static string DisplayName(string path)
    {
        var name = path[(path.LastIndexOf('\\') + 1)..];
        var shorter = TrailingId().Replace(name, "");
        return shorter.Length > 0 ? shorter : name;
    }

    [GeneratedRegex(@"[-_ ]*(S-1-5-21(-[0-9]+)+|\{[0-9A-Fa-f-]{36}\})$")]
    private static partial Regex TrailingId();

    /// <summary>Triggers and tasks are on unless they say otherwise.</summary>
    private static bool IsOn(XElement element) => Text(element, "Enabled") is not ("false" or "0");

    private static string? Text(XElement parent, string name) => parent.Element(parent.Name.Namespace + name)?.Value.Trim();

    // ─── Windows ────────────────────────────────────────────────────────────

    private static bool IsOtherUser(string user)
    {
        try
        {
            using var self = WindowsIdentity.GetCurrent();
            var mine = SignedInUser.Other is { } other ? other.Sid : self.User?.Value;
            var sid = user.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)
                ? user
                : new NTAccount(user).Translate(typeof(SecurityIdentifier)).Value;
            return mine is not null && !sid.Equals(mine, StringComparison.OrdinalIgnoreCase);
        }
        catch (SystemException)
        {
            return false; // Windows does not know the account; better one entry too many than one missing
        }
    }
}
