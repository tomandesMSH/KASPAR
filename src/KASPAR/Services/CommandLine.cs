using System.Runtime.InteropServices;
using System.Security.Principal;
using KASPAR.Models;
using KASPAR.Services.Tweaks;

namespace KASPAR.Services;

/// <summary>
/// Turns the tweaks of a profile on or off without a window, for scripts that set up a PC. A profile holds catalog ids
/// only, so this can do nothing the window could not do.
/// </summary>
internal sealed class CommandLine(
    IReadOnlyList<ScriptDefinition> scripts, IRegistryReader registry, int windowsBuild, TextWriter output,
    Func<AppliedTweakStore> applied, Func<HistoryStore> history, Func<OriginalValueStore> originals, Func<string?> findObstacle,
    Func<IReadOnlyList<ScriptDefinition>> findToolChanges)
{
    /// <summary>Exit codes. A tweak that this PC does not have is no failure, so one profile fits different PCs.</summary>
    public const int Done = 0, SomeFailed = 1, NotStarted = 2;

    private const string Usage = """
        KASPAR.exe                       Opens the window
        KASPAR.exe --apply <profile>     Turns on the tweaks of a profile
        KASPAR.exe --revert <profile>    Turns off the tweaks of a profile
        KASPAR.exe --reapply             Turns on again what Windows turned off, for example in an update
        KASPAR.exe --revert-all          Turns off the tweaks that were turned on with KASPAR, and puts back
                                         services, DNS servers, region, update pause, Windows version lock,
                                         power plan, wake settings, Windows features, startup apps,
                                         app permissions and right-click menu items
        KASPAR.exe --export <file>       Saves the tweaks that are on as a profile
        KASPAR.exe --list                Lists all tweaks with their state

        <profile> is a file from Export Profile, or the name of a preset:
        """;

    private static readonly string[] Commands = ["--apply", "--revert", "--revert-all", "--reapply", "--export", "--list", "--help"];

    /// <summary>False for anything unknown, such as the arguments of the updater; the window opens then as always.</summary>
    public static bool IsCommand(IReadOnlyList<string> args) =>
        args.Count > 0 && Commands.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    /// <summary>Runs a command on this PC and returns the exit code.</summary>
    public static int Run(IReadOnlyList<string> args)
    {
        UseConsoleOfCaller();
        return new CommandLine(
            ScriptCatalog.Categories.SelectMany(c => c.Scripts).ToList(), new SystemRegistryReader(), WindowsBuild.Number, Console.Out,
            () => new AppliedTweakStore(AppliedTweakStore.DefaultPath), () => new HistoryStore(HistoryStore.DefaultPath),
            () => OriginalValueStore.Default, FindObstacle, ToolChanges.Find).Execute(args);
    }

    internal int Execute(IReadOnlyList<string> args)
    {
        var command = args[0].ToLowerInvariant();
        try
        {
            switch (command, args.Count)
            {
                case ("--help", _):
                    WriteUsage();
                    return Done;
                case ("--list", 1):
                    List();
                    return Done;
                case ("--reapply", 1):
                    return IsBlocked() ? NotStarted : Reapply();
                case ("--revert-all", 1):
                    return IsBlocked() ? NotStarted : RevertAll();
                case ("--export", 2):
                    return Export(args[1]);
                case ("--apply", 2):
                    return Change(args[1], Apply);
                case ("--revert", 2):
                    return Change(args[1], Revert);
                default:
                    output.WriteLine($"Wrong number of arguments for {command}. Put a name with spaces in quotes.");
                    output.WriteLine();
                    WriteUsage();
                    return NotStarted;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or NotSupportedException)
        {
            output.WriteLine(ex.Message);
            return NotStarted;
        }
    }

    private void WriteUsage()
    {
        output.WriteLine(Usage);
        foreach (var preset in TweakPreset.All)
        {
            output.WriteLine($"  \"{preset.Name}\"");
        }
    }

    private void List()
    {
        foreach (var s in scripts.Where(s => s.Detect is not null))
        {
            var state = s.GetState(registry);
            var shown = state != TweakState.On && !s.IsSupportedOn(windowsBuild) ? "N/A" : state.ToString();
            output.WriteLine($"{shown,-8} {s.Id,-18} {s.Name}");
        }
    }

    private int Export(string path)
    {
        var profile = TweakProfile.FromCurrentState(scripts, registry);
        File.WriteAllText(path, profile.ToJson());
        output.WriteLine($"Exported {profile.Tweaks!.Count} enabled tweak(s) to {path}");
        return Done;
    }

    private int Change(string source, Func<TweakProfile, int> change)
    {
        var profile = TweakPreset.All.FirstOrDefault(p => p.Name.Equals(source, StringComparison.OrdinalIgnoreCase))?.ToProfile()
            ?? TweakProfile.Parse(File.ReadAllText(source));
        // After reading the profile, so a mistake in the command is reported first.
        return IsBlocked() ? NotStarted : change(profile);
    }

    private bool IsBlocked()
    {
        if (findObstacle() is not { } obstacle)
        {
            return false;
        }
        output.WriteLine(obstacle);
        return true;
    }

    /// <summary>The same as the banner in the window: only what was turned on with KASPAR and is no longer in place.</summary>
    private int Reapply()
    {
        var reverted = applied().FindReverted(scripts, registry).Select(r => r.Script).ToList();
        if (reverted.Count == 0)
        {
            output.WriteLine("Every tweak that was turned on with KASPAR is still in place.");
            return Done;
        }
        return TurnOn(reverted, "turned on again");
    }

    private int Apply(TweakProfile profile)
    {
        var plan = profile.Plan(scripts, registry, windowsBuild);
        foreach (var t in plan.AlreadyOn)
        {
            output.WriteLine($"{t.Script.Name}: already on");
        }
        foreach (var t in plan.NeedNewerWindows)
        {
            output.WriteLine($"{t.Script.Name}: skipped, needs {t.Script.RequiredWindows}");
        }
        WriteUnknown(plan.Unsupported);

        return TurnOn(plan.ToTurnOn.Select(t => t.Script).ToList(), "turned on");
    }

    private int TurnOn(List<ScriptDefinition> toRun, string doneText)
    {
        var succeeded = RunAll(toRun, s => s.Apply!, "Run", doneText);
        // As in the window, only what is confirmed as on is watched for changes by Windows.
        Remember(store => store.Add(
            succeeded.Where(s => s.GetState(registry) == TweakState.On).Select(s => s.Id), WindowsBuild.Current(registry)));
        return Finish(succeeded, toRun.Count - succeeded.Count);
    }

    private int Revert(TweakProfile profile)
    {
        var known = scripts.Where(s => s.Detect is not null && s.Revert is not null && profile.Tweaks!.Contains(s.Id))
            .Select(s => (Script: s, State: s.GetState(registry))).ToList();
        WriteUnknown(profile.Tweaks!.Distinct().Except(known.Select(k => k.Script.Id)));

        // What is only partly on may be the user's own choice, for example dark apps but light Windows.
        var unclear = known.Where(k => k.State is TweakState.Partial or TweakState.Unknown).ToList();
        foreach (var (script, state) in known.Where(k => k.State != TweakState.On))
        {
            output.WriteLine($"{script.Name}: " + state switch
            {
                TweakState.Off => "already off",
                TweakState.Partial => "left as it is, because only some of its settings are on. Use the window to revert it.",
                _ => "left as it is, because its state cannot be read",
            });
        }

        var toRevert = known.Where(k => k.State == TweakState.On).Select(k => k.Script).ToList();
        var succeeded = RunAll(toRevert, s => s.Revert!, "Revert", "turned off");
        // Even after a failed revert the user no longer wants the tweak, so stop watching it.
        Remember(store => store.Remove(known.Select(k => k.Script.Id)));
        return Finish(succeeded, toRevert.Count - succeeded.Count + unclear.Count);
    }

    /// <summary>The same as in the menu of the window. What was on before KASPAR stays on.</summary>
    private int RevertAll()
    {
        var store = applied();
        var toRevert = store.FindToUndo(scripts, registry, originals()).ToList();
        // Windows turned these off already. They must not be reported as missing from now on.
        var off = store.FindReverted(scripts, registry).Select(r => r.Script).Except(toRevert).ToList();
        var toolChanges = findToolChanges().ToList();
        var succeeded = RunAll(toRevert, s => s.Revert!, "Revert", "turned off");
        Remember(s => s.Remove(toRevert.Concat(off).Select(t => t.Id)));
        succeeded.AddRange(RunAll(toolChanges, s => s.Revert!, "Revert", "put back"));
        var count = toRevert.Count + toolChanges.Count;
        if (count == 0)
        {
            output.WriteLine("Nothing that was changed with KASPAR is left to undo.");
            return Done;
        }
        return Finish(succeeded, count - succeeded.Count);
    }

    private void WriteUnknown(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            output.WriteLine($"{id}: skipped, not supported by this version of KASPAR");
        }
    }

    private List<ScriptDefinition> RunAll(
        List<ScriptDefinition> toRun, Func<ScriptDefinition, Action> action, string historyAction, string doneText)
    {
        var succeeded = new List<ScriptDefinition>();
        if (toRun.Count == 0)
        {
            return succeeded;
        }
        var log = history();
        foreach (var s in toRun)
        {
            // Waits here: there is no window to keep alive.
            var result = ScriptRunner.RunTweakAsync(action(s)).GetAwaiter().GetResult();
            log.Add(s.Name, historyAction, result);
            if (result.Success)
            {
                succeeded.Add(s);
            }
            output.WriteLine($"{s.Name}: " + (result.Success
                ? doneText + (result.Note is { } note ? $". {note}" : "")
                : $"failed: {result.Message}"));
        }
        return succeeded;
    }

    /// <summary>The tweaks have run already, so a list that cannot be saved is only worth a warning.</summary>
    private void Remember(Action<AppliedTweakStore> change)
    {
        try
        {
            change(applied());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Could not save the list of enabled tweaks: {ex.Message}");
        }
    }

    private int Finish(List<ScriptDefinition> changed, int failed)
    {
        output.WriteLine($"Done: {changed.Count} changed, {failed} failed or left.");
        var restart = changed.Where(s => s.NeedsRestart).Select(s => s.Name).ToList();
        if (restart.Count > 0)
        {
            output.WriteLine($"Windows picks these changes up after a restart: {string.Join(", ", restart)}.");
        }
        return failed == 0 ? Done : SomeFailed;
    }

    // ─── Windows ────────────────────────────────────────────────────────────

    /// <summary>Why no tweak can be changed now, or null. Nobody may be there to read a warning, so doubtful cases stop.</summary>
    private static string? FindObstacle()
    {
        if (!AdminService.IsElevated())
        {
            return "This needs administrator rights. Run it from a terminal that was started as administrator.";
        }
        using var self = WindowsIdentity.GetCurrent();
        if (SignedInUser.Other is { Sid: null } user)
        {
            return $"KASPAR cannot reach the settings of {user.Name}, who is signed in, and would change those of {self.Name}.";
        }
        if (self.IsSystem && SignedInUser.Other is null)
        {
            return "Nobody is signed in to this session, so there are no user settings to change. Run it as the user.";
        }
        // Both would write the values saved for Revert.
        return SingleInstance.ClaimWithoutWindow() ? null : "KASPAR is open. Close it and try again.";
    }

    /// <summary>A program with windows has no console of its own. Output that goes to a file or another program works anyway.</summary>
    private static void UseConsoleOfCaller()
    {
        const int standardOutput = -11, parentProcess = -1;
        const uint disk = 1, pipe = 3; // FILE_TYPE_DISK, FILE_TYPE_PIPE
        if (GetFileType(GetStdHandle(standardOutput)) is not (disk or pipe))
        {
            AttachConsole(parentProcess);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(nint file);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
