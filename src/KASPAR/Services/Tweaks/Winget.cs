using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KASPAR.Services.Tweaks;

/// <param name="Source">Where winget gets it from: its own catalog or the Microsoft Store.</param>
internal sealed record WingetProgram(string Id, string Source);

/// <param name="Name">As Windows lists it. An older winget cuts off a long one.</param>
/// <param name="Suggested">False for a program that winget only updates when asked for it, mostly because it updates itself.</param>
internal sealed record ProgramUpdate(WingetProgram Program, string Name, string Installed, string Available, bool Suggested);

/// <summary>
/// Saves which programs winget, the package manager of Windows, knows on this PC, installs them again and updates them.
/// </summary>
internal static partial class Winget
{
    private const string Family = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";

    private const string OwnId = "Microsoft.AppInstaller";

    // Exit codes of winget.exe, from returnCodes.md in the winget-cli repository.
    private const int NothingFound = unchecked((int)0x8A150014);
    private const int UpdateNotApplicable = unchecked((int)0x8A15002B);
    private const int VersionNotNewer = unchecked((int)0x8A15004F);
    private const int PackageAlreadyInstalled = unchecked((int)0x8A150061);
    private const int AlreadyInstalled = unchecked((int)0x8A15010D);
    private const int HigherVersionInstalled = unchecked((int)0x8A15010E);
    private const int RestartToFinish = unchecked((int)0x8A150109);
    private const int RestartStarted = unchecked((int)0x8A15010B);

    /// <summary>
    /// The path of winget.exe. From its own folder in Program Files, because the winget on the PATH is in a folder of the
    /// user, where any program could have put another one that would then run with administrator rights.
    /// </summary>
    /// <exception cref="InvalidOperationException">It cannot be used; the message is user-facing.</exception>
    public static string FindTool()
    {
        if (SignedInUser.Other is { } other)
        {
            // It only works for the account it runs as, and programs could end up there.
            throw new InvalidOperationException($"winget would work for {Environment.UserName} and not for {other.Name}");
        }
        return AppPackages.InstallFolder(Family) is { } folder && Path.Combine(folder, "winget.exe") is var tool && File.Exists(tool)
            ? tool
            : throw new InvalidOperationException("winget is missing. Install App Installer from the Microsoft Store");
    }

    /// <summary>Writes the programs of this PC to a file that "winget import" can read too, and returns them.</summary>
    internal static IReadOnlyList<WingetProgram> Export(string file, string tool, PcBackup.Runner run)
    {
        // Programs that no source has are only a warning, so an error means that there is no complete list.
        var code = run(tool, $"export --output \"{file}\" --accept-source-agreements");
        if (code != 0)
        {
            File.Delete(file);
            throw new InvalidOperationException($"winget could not list the programs (error {code:X8})");
        }
        return Read(file);
    }

    /// <summary>The programs in a file of "winget export"; none if it is missing or something else.</summary>
    internal static IReadOnlyList<WingetProgram> Read(string file)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(file));
            return json.RootElement.GetProperty("Sources").EnumerateArray()
                .SelectMany(source =>
                {
                    var name = source.GetProperty("SourceDetails").GetProperty("Name").GetString();
                    return source.GetProperty("Packages").EnumerateArray()
                        .Select(p => new WingetProgram(p.GetProperty("PackageIdentifier").GetString() ?? "", name ?? ""));
                })
                // Only the sources every PC has. The ids become part of a command line, so nothing else may be in them.
                .Where(p => p.Source is "winget" or "msstore" && Id().IsMatch(p.Id))
                .Distinct()
                .ToList();
        }
        // The last two: valid JSON, but not built like a file of winget.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The programs on this PC that have a newer version, those that are not suggested last.</summary>
    /// <exception cref="InvalidOperationException">winget cannot be used; the message is user-facing.</exception>
    public static IReadOnlyList<ProgramUpdate> FindUpdates()
    {
        var tool = FindTool();
        var timeout = TimeSpan.FromMinutes(5);
        var folder = Directory.CreateTempSubdirectory("kaspar-");
        try
        {
            return FindUpdates(Path.Combine(folder.FullName, "winget.json"), tool,
                (file, arguments) => SystemCommand.Run(file, arguments, timeout),
                arguments => SystemCommand.Read(tool, arguments, timeout, Encoding.UTF8));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <param name="file">Where the list of all programs may be written to.</param>
    /// <param name="read">Runs winget and also returns what it prints.</param>
    internal static IReadOnlyList<ProgramUpdate> FindUpdates(
        string file, string tool, PcBackup.Runner run, Func<string, (int ExitCode, string Output)> read)
    {
        var programs = Export(file, tool, run);
        var (code, output) = read("upgrade --accept-source-agreements");
        return code is 0 or NothingFound or UpdateNotApplicable
            ? ParseUpdates(output, programs)
            : throw new InvalidOperationException($"winget could not look for updates ({Describe(code)})");
    }

    /// <summary>
    /// Reads the tables of "winget upgrade", which cannot print anything easier to read. Their headers are translated and the columns
    /// move with wide characters, so a row is found by the id in it. It is followed by the two versions and the source.
    /// </summary>
    /// <param name="programs">What winget knows on this PC. An older winget cuts off long ids, and these are complete.</param>
    internal static IReadOnlyList<ProgramUpdate> ParseUpdates(string output, IReadOnlyList<WingetProgram> programs)
    {
        // An animation can come before the text in the same line.
        var lines = output.Split('\n').Select(l => l.TrimEnd().Split('\r')[^1]).ToList();
        var updates = new List<ProgramUpdate>();
        var tables = 0;
        var suggested = true;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length >= 10 && lines[i].All(c => c == '-'))
            {
                // Further tables have the programs that winget leaves out of "upgrade --all". If there are no others it
                // is the first one, but still has a sentence between an empty line and its header.
                suggested = tables++ == 0 && !(i >= 3 && lines[i - 2].Length > 0 && lines[i - 3].Length == 0);
            }
            else if (tables > 0 && ParseRow(lines[i], programs, suggested) is { } update
                && updates.All(u => u.Program != update.Program))
            {
                updates.Add(update);
            }
        }
        // winget itself comes last, so its update cannot get in the way of the others.
        return updates.OrderBy(u => u.Program.Id == OwnId).ToList();
    }

    private static ProgramUpdate? ParseRow(string line, IReadOnlyList<WingetProgram> programs, bool suggested)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // From the right, because the name can contain an id too.
        for (var i = words.Length - 3; i > 0; i--)
        {
            if (FindProgram(words[i], programs) is not { } program)
            {
                continue;
            }
            var versions = words[(i + 1)..];
            if (versions[^1] is "winget" or "msstore")
            {
                versions = versions[..^1];
            }
            // The installed version can have a space, such as "< 1.2".
            return versions.Length < 2 ? null : new ProgramUpdate(
                program, string.Join(' ', words[..i]), string.Join(' ', versions[..^1]), versions[^1], suggested);
        }
        return null;
    }

    /// <summary>Null if there is none, or if an id is cut off so short that it could be several.</summary>
    private static WingetProgram? FindProgram(string id, IReadOnlyList<WingetProgram> programs)
    {
        if (!id.EndsWith('…'))
        {
            return programs.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }
        var found = id.Length < 4 ? [] : programs.Where(p => p.Id.StartsWith(id[..^1], StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Installs the newest version of a program that is there already.</summary>
    /// <returns>True if a restart has to finish it.</returns>
    /// <exception cref="InvalidOperationException">It did not work; the message is user-facing.</exception>
    public static bool Update(ProgramUpdate update) =>
        Update(update.Program, FindTool(), (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(30)));

    internal static bool Update(WingetProgram program, string tool, PcBackup.Runner run)
    {
        int code;
        try
        {
            code = run(tool, Arguments("upgrade", program));
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("did not finish in time");
        }
        return code switch
        {
            0 or VersionNotNewer or HigherVersionInstalled => false,
            RestartToFinish or RestartStarted => true,
            // For an installation this means that the program is there. Here it was in the list and still has to be updated.
            UpdateNotApplicable => throw new InvalidOperationException("winget has no update that fits how it was installed"),
            _ => throw new InvalidOperationException(Describe(code)),
        };
    }

    /// <summary>Both values were checked in <see cref="Read"/>.</summary>
    private static string Arguments(string command, WingetProgram program) =>
        $"{command} --id \"{program.Id}\" --exact --source {program.Source} --silent --accept-package-agreements --accept-source-agreements";

    /// <summary>Installs the newest version of each program. One that does not work does not stop the others.</summary>
    /// <param name="log">Gets a line for each program, because all of them together can take an hour.</param>
    internal static BackupOutcome Install(IReadOnlyList<WingetProgram> programs, string tool, PcBackup.Runner run, Action<string> log)
    {
        int installed = 0, present = 0;
        var needsRestart = false;
        var failed = new List<string>();
        for (var i = 0; i < programs.Count; i++)
        {
            var program = programs[i];
            log($"{program.Id} ({i + 1} of {programs.Count})...");
            string? problem = null;
            try
            {
                var code = run(tool, Arguments("install", program));
                switch (code)
                {
                    case 0:
                        installed++;
                        break;
                    case RestartToFinish or RestartStarted:
                        installed++;
                        needsRestart = true;
                        break;
                    case UpdateNotApplicable or VersionNotNewer or PackageAlreadyInstalled or AlreadyInstalled or HigherVersionInstalled:
                        present++;
                        break;
                    default:
                        problem = Describe(code);
                        break;
                }
            }
            catch (TimeoutException)
            {
                problem = "did not finish in time";
            }
            if (problem is not null)
            {
                failed.Add($"{program.Id}: {problem}");
                log($"{program.Id}: {problem}");
            }
        }

        var done = $"{installed} program(s) installed" + (present > 0 ? $", {present} already there" : "");
        return failed.Count == 0
            ? new BackupOutcome(done, needsRestart)
            : throw new InvalidOperationException(
                $"{done}, {failed.Count} failed: {string.Join(", ", failed)}" + (needsRestart ? ". Restart the PC to finish the others" : ""));
    }

    private static string Describe(int code) => unchecked((uint)code) switch
    {
        0x8A150010 or 0x8A150113 => "not made for this PC",
        0x8A150014 => "no longer offered",
        0x8A15000F or 0x8A150015 or 0x8A15006D => "its catalog cannot be reached",
        0x8A150068 => "held back with winget pin",
        0x8A15007D => "belongs to one account and cannot be changed with administrator rights",
        0x8A15008E or 0x8A150114 => "cannot be updated, uninstall it and install the new version",
        0x8A150056 => "has to be installed without administrator rights",
        0x8A150101 or 0x8A150103 or 0x8A150111 => "is open, close it first",
        0x8A150102 => "Windows is installing something else",
        0x8A150105 => "the drive is full",
        0x8A150107 => "no internet connection",
        0x8A15010A => "restart the PC and try again",
        0x8A15010F => "blocked by a policy",
        var other => $"error {other:X8}",
    };

    /// <summary>What winget allows in an id, and not a dash first, which would make it an option.</summary>
    [GeneratedRegex(@"^[^\s\\/:*?""<>|\p{C}-][^\s\\/:*?""<>|\p{C}]*\z")]
    private static partial Regex Id();
}
