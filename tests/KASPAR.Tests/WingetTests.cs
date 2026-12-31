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

    [Fact]
    public void A_program_that_hangs_does_not_stop_the_others()
    {
        var calls = 0;
        var error = Assert.Throws<InvalidOperationException>(() => Winget.Install([SevenZip, Store], "winget",
            (_, _) => ++calls == 1 ? throw new TimeoutException() : 0, _log.Add));
        Assert.StartsWith("1 program(s) installed, 1 failed: 7zip.7zip: did not finish", error.Message);
    }
}
