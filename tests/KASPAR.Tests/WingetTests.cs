using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class WingetTests : IDisposable
{
    /// <summary>Like a file of "winget export", with things KASPAR must not hand to winget added to it.</summary>
    internal const string Exported = """
        {
          "$schema": "https://aka.ms/winget-packages.schema.2.0.json",
          "CreationDate": "2026-12-31T04:00:00.000-00:00",
          "Sources": [
            {
              "Packages": [
                { "PackageIdentifier": "7zip.7zip" },
                { "PackageIdentifier": "Notepad++.Notepad++", "Version": "8.8" },
                { "PackageIdentifier": "7zip.7zip" },
                { "PackageIdentifier": "a.b\" --override \"evil" },
                { "PackageIdentifier": "--manifest" },
                { "PackageIdentifier": "" }
              ],
              "SourceDetails": { "Argument": "https://cdn.winget.microsoft.com/cache", "Identifier": "Microsoft.Winget.Source_8wekyb3d8bbwe", "Name": "winget", "Type": "Microsoft.PreIndexed.Package" }
            },
            {
              "Packages": [ { "PackageIdentifier": "9WZDNCRFJ3TJ" } ],
              "SourceDetails": { "Argument": "https://storeedgefd.dsx.mp.microsoft.com/v9.0", "Identifier": "StoreEdgeFD", "Name": "msstore", "Type": "Microsoft.Rest" }
            },
            {
              "Packages": [ { "PackageIdentifier": "Some.Tool" } ],
              "SourceDetails": { "Argument": "https://example.com", "Identifier": "x", "Name": "company", "Type": "Microsoft.Rest" }
            }
          ]
        }
        """;

    private static readonly WingetProgram SevenZip = new("7zip.7zip", "winget");
    private static readonly WingetProgram Store = new("9WZDNCRFJ3TJ", "msstore");

    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
    private readonly List<string> _commands = [];
    private readonly List<string> _log = [];

    private string FilePath => Path.Combine(_dir, "winget.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Stands in for winget and ends with these exit codes, one after another.</summary>
    private PcBackup.Runner Tool(params uint[] exitCodes)
    {
        var next = 0;
        return (tool, arguments) =>
        {
            _commands.Add($"{tool} {arguments}");
            return unchecked((int)exitCodes[next++]);
        };
    }

    [Fact]
    public void Reads_each_program_of_the_known_sources_once_and_nothing_that_is_not_an_id()
    {
        File.WriteAllText(FilePath, Exported);
        Assert.Equal([SevenZip, new("Notepad++.Notepad++", "winget"), Store], Winget.Read(FilePath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("""{ "Tweaks": [] }""")]
    [InlineData("""{ "Sources": 5 }""")]
    [InlineData("""{ "Sources": [ { "Packages": [ "7zip.7zip" ], "SourceDetails": { "Name": "winget" } } ] }""")]
    [InlineData("""{ "Sources": [ { "Packages": [ { "PackageIdentifier": 7 } ], "SourceDetails": { "Name": "winget" } } ] }""")]
    public void Another_file_has_no_programs(string text)
    {
        Assert.Empty(Winget.Read(FilePath));
        File.WriteAllText(FilePath, text);
        Assert.Empty(Winget.Read(FilePath));
    }

    [Fact]
    public void Export_returns_what_winget_wrote()
    {
        var programs = Winget.Export(FilePath, "winget", (tool, arguments) =>
        {
            Assert.Equal($"export --output \"{FilePath}\" --accept-source-agreements", arguments);
            File.WriteAllText(FilePath, Exported);
            return 0;
        });
        Assert.Equal(3, programs.Count);
    }

    [Fact]
    public void An_export_that_fails_leaves_no_file()
    {
        File.WriteAllText(FilePath, Exported);
        var error = Assert.Throws<InvalidOperationException>(() => Winget.Export(FilePath, "winget", Tool(0x8A150001)));
        Assert.Contains("8A150001", error.Message);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Programs_are_installed_one_by_one()
    {
        var outcome = Winget.Install([SevenZip, Store], "winget", Tool(0, 0), _log.Add);

        Assert.Equal(new BackupOutcome("2 program(s) installed"), outcome);
        Assert.Equal(
        [
            "winget install --id \"7zip.7zip\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements",
            "winget install --id \"9WZDNCRFJ3TJ\" --exact --source msstore --silent --accept-package-agreements --accept-source-agreements",
        ], _commands);
        Assert.Equal(["7zip.7zip (1 of 2)...", "9WZDNCRFJ3TJ (2 of 2)..."], _log);
    }

    [Theory]
    [InlineData(0x8A15002B)]
    [InlineData(0x8A150061)]
    [InlineData(0x8A15010D)]
    public void A_program_that_is_there_already_is_no_error(uint exitCode) => Assert.Equal(
        new BackupOutcome("1 program(s) installed, 1 already there"),
        Winget.Install([SevenZip, Store], "winget", Tool(exitCode, 0), _log.Add));

    [Fact]
    public void Tells_when_a_restart_is_needed() =>
        Assert.True(Winget.Install([SevenZip, Store], "winget", Tool(0x8A150109, 0), _log.Add).NeedsRestart);

    [Fact]
    public void A_program_that_fails_is_named_and_does_not_stop_the_others()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => Winget.Install([SevenZip, Store, SevenZip], "winget", Tool(0x8A150056, 0x8A150109, 0x80070005), _log.Add));

        Assert.Equal("1 program(s) installed, 2 failed: 7zip.7zip: has to be installed without administrator rights, "
            + "7zip.7zip: error 80070005. Restart the PC to finish the others", error.Message);
        Assert.Equal(3, _commands.Count);
    }

    private static readonly WingetProgram Discord = new("Discord.Discord", "winget");
    private static readonly WingetProgram Runtime = new("Microsoft.VCRedist.2015+.x64", "winget");
    private static readonly WingetProgram Own = new("Microsoft.AppInstaller", "winget");
    private static readonly WingetProgram[] Known = [SevenZip, Store, Discord, Runtime, new("Microsoft.VCRedist.2015+.x86", "winget"), Own];

    /// <summary>Like the output of an older winget on a German Windows, with its animation in front.</summary>
    private const string Upgrades = "\r   - \r   \\ \r                    \r"
        + """
        Name                                 ID                      Version        Verfügbar      Quelle
        ------------------------------------------------------------------------------------------------
        App-Installer                        Microsoft.AppInstaller  1.25.340.0     1.26.400.0     winget
        7-Zip 7zip.7zip (x64)                7zip.7zip               < 24.09        25.01          winget
        電卓アプリ                           9WZDNCRFJ3TJ            1.0            1.1            msstore
        Microsoft Visual C++ 2015-2022 Redi… Microsoft.VCRedist.201… 14.40.33810.0  14.44.35211.0  winget
        Visual C++ x64                       Microsoft.VCRedist.2015+.x64 14.40     14.44          winget
        Unknown Tool                         Some.Tool               1.0            2.0            winget
        6 Aktualisierungen verfügbar.

        Für die folgenden Pakete ist ein Upgrade verfügbar, aber es muss ausdrücklich angegeben werden:
        Name    ID              Version  Verfügbar Quelle
        -------------------------------------------------
        Discord Discord.Discord 1.0.9170 1.0.9200  winget
        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Finds_updates_in_what_winget_prints(string newLine) => Assert.Equal(
        [
            new ProgramUpdate(SevenZip, "7-Zip 7zip.7zip (x64)", "< 24.09", "25.01", true),
            new ProgramUpdate(Store, "電卓アプリ", "1.0", "1.1", true),
            // The row before has an id that could also be the one for x86.
            new ProgramUpdate(Runtime, "Visual C++ x64", "14.40", "14.44", true),
            new ProgramUpdate(Discord, "Discord", "1.0.9170", "1.0.9200", false),
            new ProgramUpdate(Own, "App-Installer", "1.25.340.0", "1.26.400.0", true),
        ], Winget.ParseUpdates(Upgrades.ReplaceLineEndings(newLine), Known));

    [Fact]
    public void An_id_that_is_cut_off_is_completed_if_only_one_fits() => Assert.Equal(
        [new ProgramUpdate(Discord, "Discord", "1", "2", true)],
        Winget.ParseUpdates("Name Id Version Available\n----------\nDiscord Discord.Dis… 1 2\n", Known));

    [Fact]
    public void A_program_that_updates_itself_is_not_suggested_when_it_is_the_only_one() => Assert.False(Assert.Single(
        Winget.ParseUpdates("\nThese need to be named:\nName Id Version Available Source\n----------\nDiscord Discord.Discord 1 2 winget\n", Known)).Suggested);

    [Theory]
    [InlineData("")]
    [InlineData("No installed package found matching input criteria.\r\n")]
    [InlineData("Discord Discord.Discord 1 2 winget")] // not in a table
    [InlineData("----------\nDiscord Discord.Discord 1 winget")] // no newer version
    [InlineData("----------\nDiscord.Discord 1 2 winget")] // no name
    public void Other_text_has_no_updates(string output) => Assert.Empty(Winget.ParseUpdates(output, Known));

    [Fact]
    public void Looks_for_updates_of_the_exported_programs()
    {
        IReadOnlyList<ProgramUpdate> Find(uint exitCode) => Winget.FindUpdates(FilePath, "winget",
            (_, _) =>
            {
                File.WriteAllText(FilePath, Exported);
                return 0;
            },
            arguments =>
            {
                Assert.Equal("upgrade --accept-source-agreements", arguments);
                return (unchecked((int)exitCode), "----------\n7-Zip 7zip.7zip 24.09 25.01 winget");
            });

        Assert.Equal([new ProgramUpdate(SevenZip, "7-Zip", "24.09", "25.01", true)], Find(0));
        Assert.Contains("8A150001", Assert.Throws<InvalidOperationException>(() => Find(0x8A150001)).Message);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0x8A15004F, false)] // updated by something else meanwhile
    [InlineData(0x8A150109, true)]
    public void Updates_a_program(uint exitCode, bool needsRestart)
    {
        Assert.Equal(needsRestart, Winget.Update(SevenZip, "winget", Tool(exitCode)));
        Assert.Equal(
            ["winget upgrade --id \"7zip.7zip\" --exact --source winget --silent --accept-package-agreements --accept-source-agreements"], _commands);
    }

    [Theory]
    [InlineData(0x8A15002B, "winget has no update that fits how it was installed")]
    [InlineData(0x8A150101, "is open, close it first")]
    [InlineData(0x80070005, "error 80070005")]
    public void Says_why_a_program_was_not_updated(uint exitCode, string problem) => Assert.Equal(problem,
        Assert.Throws<InvalidOperationException>(() => Winget.Update(SevenZip, "winget", Tool(exitCode))).Message);

    [Fact]
    public void A_program_that_hangs_does_not_stop_the_others()
    {
        var calls = 0;
        var error = Assert.Throws<InvalidOperationException>(() => Winget.Install([SevenZip, Store], "winget",
            (_, _) => ++calls == 1 ? throw new TimeoutException() : 0, _log.Add));
        Assert.StartsWith("1 program(s) installed, 1 failed: 7zip.7zip: did not finish", error.Message);
    }
}
