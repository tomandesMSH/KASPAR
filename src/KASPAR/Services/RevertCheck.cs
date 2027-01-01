using System.Diagnostics;
using System.Runtime.InteropServices;
using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Services;

/// <summary>
/// Looks at sign-in whether Windows turned off tweaks, and says so. Without it nobody notices before KASPAR is opened again.
/// </summary>
/// <remarks>
/// It only tells and never turns them on by itself. That would need a start with administrator rights, and KASPAR is
/// installed in a folder where every program of the user can replace KASPAR.exe and would get those rights too.
/// </remarks>
internal static class RevertCheck
{
    public const string Argument = "--check-reverted";
    private const string EntryName = "KASPAR";
    private const int MaxNames = 10;

    /// <summary>What the user has been told about already. A file of its own, because the window may be saving its files now.</summary>
    private static string ReportedPath => Path.Combine(Path.GetDirectoryName(AppliedTweakStore.DefaultPath)!, "reported-reverts.txt");

    // ─── Start with Windows ─────────────────────────────────────────────────

    /// <summary>False also if the user turned the entry off in Task Manager or in the Startup Apps tool.</summary>
    public static bool IsOn(IRegistry registry) => StartupApps.FindInUserRun(registry, EntryName) is { Enabled: true };

    public static void TurnOn(IRegistry registry, string exePath)
    {
        registry.WriteValue(RegistryHive.CurrentUser, StartupApps.RunKey, EntryName, CommandFor(exePath));
        // Otherwise a note from Task Manager that turned it off earlier would still count.
        if (StartupApps.FindInUserRun(registry, EntryName) is { Enabled: false } entry)
        {
            StartupApps.SetEnabled(registry, entry, true);
        }
    }

    public static void TurnOff(IRegistry registry)
    {
        var entry = StartupApps.FindInUserRun(registry, EntryName);
        registry.DeleteValue(RegistryHive.CurrentUser, StartupApps.RunKey, EntryName);
        if (entry is not null)
        {
            registry.DeleteValue(entry.Hive, entry.ApprovalKey, entry.ApprovalName);
        }
    }

    /// <summary>Corrects the entry after KASPAR was moved. One that still leads to a KASPAR stays as it is.</summary>
    public static void Repair(IRegistry registry, string exePath, Func<string, bool> fileExists)
    {
        if (StartupApps.FindInUserRun(registry, EntryName) is { } entry
            && !(StartupApps.ExecutablePath(entry.Command) is { } path && fileExists(path)))
        {
            registry.WriteValue(RegistryHive.CurrentUser, StartupApps.RunKey, EntryName, CommandFor(exePath));
        }
    }

    private static string CommandFor(string exePath) => $"\"{exePath}\" {Argument}";

    // ─── The check ──────────────────────────────────────────────────────────

    /// <summary>
    /// Asks whether to open KASPAR if Windows turned off something the user has not been told about yet.
    /// Returns true if the user wants it opened.
    /// </summary>
    /// <param name="ask">Shows the message; true for yes.</param>
    internal static bool Check(
        IEnumerable<ScriptDefinition> scripts, IRegistryReader registry, AppliedTweakStore applied, string reportedPath, Func<string, bool> ask)
    {
        IReadOnlyList<RevertedTweak> reverted;
        HashSet<string> reported;
        try
        {
            reverted = applied.FindReverted(scripts, registry);
            reported = SavedFile.Read(reportedPath)?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet() ?? [];
        }
        catch (IOException)
        {
            return false; // Nobody asked for anything right now; the next sign-in tries again.
        }

        var open = reverted.Any(r => !reported.Contains(Key(r))) && ask(Message(reverted));
        // Afterwards, so that a sign-out while the message is open does not count as told.
        if (!reported.SetEquals(reverted.Select(Key)))
        {
            Remember(reportedPath, reverted.Select(Key));
        }
        return open;
    }

    /// <summary>With the build, so a tweak that was turned on again and is reverted by a later update is reported again.</summary>
    private static string Key(RevertedTweak r) => $"{r.Script.Id} {r.AppliedOnBuild}";

    internal static string Message(IReadOnlyList<RevertedTweak> reverted)
    {
        var names = reverted.Take(MaxNames).Select(r => $"- {r.Script.Name}").ToList();
        if (reverted.Count > MaxNames)
        {
            names.Add($"and {reverted.Count - MaxNames} more");
        }
        return (reverted.Count == 1 ? "A tweak that you turned on with KASPAR is" : $"{reverted.Count} tweaks that you turned on with KASPAR are")
            + $" no longer in place, for example because of a Windows update:\n\n{string.Join("\n", names)}\n\n"
            + $"Open KASPAR to turn {(reverted.Count == 1 ? "it" : "them")} on again?";
    }

    private static void Remember(string path, IEnumerable<string> keys)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It only means that the same message comes again.
        }
    }

    // ─── Windows ────────────────────────────────────────────────────────────

    /// <summary>What the entry in the registry starts.</summary>
    public static void Run()
    {
        if (!Check(ScriptCatalog.Categories.SelectMany(c => c.Scripts), new SystemRegistryReader(),
                new AppliedTweakStore(AppliedTweakStore.DefaultPath), ReportedPath, Ask))
        {
            return;
        }
        // The same as opening it by hand, with the usual administrator prompt. Its banner offers to reapply or to keep them off.
        using var _ = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true });
    }

    /// <summary>For the uninstaller, which must not fail because of this.</summary>
    public static void RemoveEntry()
    {
        try
        {
            TurnOff(new SystemRegistry());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
        }
    }

    private static bool Ask(string message)
    {
        const uint yesNo = 0x4, warning = 0x30, setForeground = 0x10000;
        const int yes = 6;
        return MessageBox(0, message, "KASPAR", yesNo | warning | setForeground) == yes;
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(nint owner, string text, string caption, uint type);
}
