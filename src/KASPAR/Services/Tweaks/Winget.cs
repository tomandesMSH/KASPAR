using System.Text.Json;
using System.Text.RegularExpressions;

namespace KASPAR.Services.Tweaks;

/// <param name="Source">Where winget gets it from: its own catalog or the Microsoft Store.</param>
internal sealed record WingetProgram(string Id, string Source);

/// <summary>Saves which programs winget, the package manager of Windows, knows on this PC and installs them again.</summary>
internal static partial class Winget
{
    private const string Family = "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe";

    // Exit codes of winget.exe, from returnCodes.md in the winget-cli repository.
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
                var code = run(tool, $"install --id \"{program.Id}\" --exact --source {program.Source} --silent "
                    + "--accept-package-agreements --accept-source-agreements");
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
        0x8A150056 => "has to be installed without administrator rights",
        0x8A150101 or 0x8A150103 => "is open, close it first",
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
