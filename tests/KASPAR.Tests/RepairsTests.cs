using System.Diagnostics;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

[Collection(ChangesWindows.Name)]
public sealed class RepairsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("kaspar").FullName;
    private string Folder => Path.Combine(_root, "SoftwareDistribution");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Percentages_are_found_across_pieces()
    {
        var parser = new PercentParser();
        Assert.Null(parser.Read("Deployment Image Servicing\r\n[====   4"));
        Assert.Equal(40, parser.Read("0.5%   ]"));
        Assert.Null(parser.Read("\r\n"));
        Assert.Equal(62, parser.Read("[== 55,0% ][== 62.3 % ]"));
        Assert.Equal(100, parser.Read("100%"));
    }

    [Fact]
    public void Percentages_are_found_in_the_output_of_sfc() =>
        Assert.Equal(7, new PercentParser().Read("V\0e\0r\0i\0f\0i\0c\0a\0t\0i\0o\0n\0 \07\0%\0"));

    [Fact]
    public void Deletes_the_files_of_the_print_queue_and_nothing_below()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "sub"));
        File.WriteAllText(Path.Combine(Folder, "00002.SPL"), "x");
        File.WriteAllText(Path.Combine(Folder, "sub", "keep"), "x");

        Assert.Equal(0, Repairs.DeleteFiles(Folder));

        Assert.Empty(Directory.GetFiles(Folder));
        Assert.True(File.Exists(Path.Combine(Folder, "sub", "keep")));
        Assert.Equal(0, Repairs.DeleteFiles(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void Folder_is_gone_with_what_an_earlier_run_left()
    {
        Directory.CreateDirectory(Path.Combine(Folder, "Download"));
        File.WriteAllText(Path.Combine(Folder, "Download", "update.cab"), "x");
        Directory.CreateDirectory(Folder + ".kaspar-old");

        Repairs.MoveAwayAndDelete(Folder);
        Assert.Empty(Directory.GetFileSystemEntries(_root));

        Repairs.MoveAwayAndDelete(Folder); // nothing there is fine too
    }

    // ─── Real Windows ───────────────────────────────────────────────────────

    private static void Run(string name) => Repairs.All.Single(r => r.Name == name).Run(_ => { });

    [SystemFact]
    public void Print_queue_is_emptied_and_the_service_runs_again()
    {
        SystemCommand.Run("sc.exe", "config Spooler start= demand", TimeSpan.FromMinutes(1)); // may be off on a server
        var job = Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS", "99999.SPL");
        File.WriteAllText(job, "x");

        Run("Printer does not print");

        Assert.False(File.Exists(job));
        Assert.NotEmpty(Process.GetProcessesByName("spoolsv"));
    }

    [SystemFact]
    public void Windows_Update_starts_over()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution");
        var marker = Path.Combine(folder, "kaspar-test.txt");
        Directory.CreateDirectory(folder);
        File.WriteAllText(marker, "x");

        Run("Windows Update fails");

        Assert.False(File.Exists(marker));
    }

    [SystemFact]
    public void A_failing_tool_reports_its_exit_code()
    {
        Assert.Equal(0, SystemCommand.Run("ipconfig.exe", "/flushdns", TimeSpan.FromMinutes(1)));
        Assert.NotEqual(0, SystemCommand.Run("net.exe", "start kaspar-no-such-service", TimeSpan.FromMinutes(1)));
        Assert.Throws<TimeoutException>(() => SystemCommand.Run("ping.exe", "-n 30 127.0.0.1", TimeSpan.FromSeconds(1)));
    }
}
