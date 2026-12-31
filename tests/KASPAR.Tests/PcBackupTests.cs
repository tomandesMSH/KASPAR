using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class PcBackupTests : IDisposable
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private readonly string _dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).FullName;
    private readonly List<string> _commands = [];

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>Stands in for the tool of Windows: creates these files in the backup and ends with this exit code.</summary>
    private PcBackup.Runner Tool(int exitCode, params string[] files) => (tool, arguments) =>
    {
        _commands.Add($"{tool} {arguments}");
        files.ToList().ForEach(Create);
        return exitCode;
    };

    private void Create(string file)
    {
        var path = Path.Combine([_dir, .. file.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
    }

    [Fact]
    public void Drivers_are_exported_and_counted()
    {
        var outcome = PcBackup.SaveDrivers(_dir, Tool(0, "Drivers/a.inf_1/a.inf", "Drivers/a.inf_1/a.sys", "Drivers/b.inf_1/b.inf"));

        Assert.Equal("2 driver(s) saved", outcome.Message);
        Assert.Equal([$"pnputil.exe /export-driver * \"{Path.Combine(_dir, "Drivers")}\""], _commands);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(259)]
    public void A_PC_without_own_drivers_is_no_error_and_leaves_no_folder(int exitCode)
    {
        Assert.Contains("come with Windows", PcBackup.SaveDrivers(_dir, Tool(exitCode)).Message);
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact]
    public void An_incomplete_export_is_an_error()
    {
        var error = Assert.Throws<InvalidOperationException>(() => PcBackup.SaveDrivers(_dir, Tool(112, "Drivers/a/a.inf")));
        Assert.Contains("1 were saved", error.Message);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(259, false)]
    [InlineData(3010, true)]
    public void Restoring_drivers_tells_when_a_restart_is_needed(int exitCode, bool needsRestart)
    {
        Assert.Equal(needsRestart, PcBackup.RestoreDrivers(_dir, Tool(exitCode)).NeedsRestart);
        Assert.Equal([$"pnputil.exe /add-driver \"{Path.Combine(_dir, "Drivers", "*.inf")}\" /subdirs /install"], _commands);
    }

    [Fact]
    public void A_driver_that_Windows_refuses_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => PcBackup.RestoreDrivers(_dir, Tool(2)));

    [Fact]
    public void Wifi_networks_are_saved_and_added_one_by_one()
    {
        Assert.Equal("2 Wi-Fi network(s) saved", PcBackup.SaveWifi(_dir, Tool(0, "Wi-Fi/Home.xml", "Wi-Fi/Work.xml")).Message);
        _commands.Clear();

        Assert.Equal("2 Wi-Fi network(s) added", PcBackup.RestoreWifi(_dir, Tool(0)).Message);
        Assert.Contains($"netsh.exe wlan add profile filename=\"{Path.Combine(_dir, "Wi-Fi", "Home.xml")}\" user=all", _commands);
        Assert.Equal(2, _commands.Count);

        var error = Assert.Throws<InvalidOperationException>(() => PcBackup.RestoreWifi(_dir, Tool(1)));
        Assert.StartsWith("0 of 2", error.Message);
    }

    [Fact]
    public void Without_saved_networks_no_folder_is_left()
    {
        Assert.Throws<InvalidOperationException>(() => PcBackup.SaveWifi(_dir, Tool(1)));
        Assert.Empty(Directory.GetDirectories(_dir));
    }

    [Fact]
    public void Programs_are_listed_once_without_parts_of_others()
    {
        var registry = new FakeRegistry();
        void Add(RegistryHive hive, string key, string name, object value) => registry.Values[(hive, key, name)] = value;
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\b", "DisplayName", "Beta");
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\b", "DisplayVersion", "2.0");
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\part", "DisplayName", "Part of Beta");
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\part", "SystemComponent", 1);
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\update", "DisplayName", "Update for Beta");
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\update", "ParentKeyName", "b");
        Add(RegistryHive.LocalMachine, $@"{Uninstall}\nameless", "DisplayVersion", "1");
        Add(RegistryHive.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\b", "DisplayName", "Beta (2.0)");
        Add(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\a", "DisplayName", "Alpha 1.5");
        Add(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall\a", "DisplayVersion", "1.5");

        Assert.Equal(["Alpha 1.5", "Beta (2.0)"], PcBackup.Programs(registry));

        Assert.Equal("3 program(s) listed, Restore can install 2 again", PcBackup.SavePrograms(_dir, registry, () => ["Store app"], _ => 2).Message);
        var text = File.ReadAllText(Path.Combine(_dir, "Programs.txt"));
        Assert.Contains("Beta (2.0)", text);
        Assert.Contains("Store app", text);

        // The programs are still saved if Windows does not list its apps.
        Assert.StartsWith("2 program(s) listed", PcBackup.SavePrograms(_dir, registry, () => throw new IOException("broken"), _ => 0).Message);
        Assert.Contains("Could not be read: broken", File.ReadAllText(Path.Combine(_dir, "Programs.txt")));

        // The same without winget, which older versions of Windows do not have.
        Assert.Equal("3 program(s) listed, but Restore cannot install them again (no winget)", PcBackup.SavePrograms(
            _dir, registry, () => ["Store app"], _ => throw new InvalidOperationException("no winget")).Message);
        Assert.Contains("Store app", File.ReadAllText(Path.Combine(_dir, "Programs.txt")));
    }

    [Fact]
    public void A_new_backup_never_goes_into_an_old_one()
    {
        var day = new DateTime(2026, 12, 30);
        var first = PcBackup.NewFolder(_dir, day);
        Assert.Equal("KASPAR backup 2026-12-30", Path.GetFileName(first));
        Directory.CreateDirectory(first);
        Assert.Equal("KASPAR backup 2026-12-30 (2)", Path.GetFileName(PcBackup.NewFolder(_dir, day)));
    }

    [Fact]
    public void A_backup_is_found_by_its_folder_or_the_one_above()
    {
        Assert.Null(PcBackup.Find(_dir));
        Assert.Null(PcBackup.Find(Path.Combine(_dir, "missing")));

        Create("KASPAR backup 2026-12-29/Programs.txt"); // nothing to put back
        Assert.Null(PcBackup.Find(_dir));

        Create("KASPAR backup 2026-12-30/Wi-Fi/Home.xml");
        var backup = Path.Combine(_dir, "KASPAR backup 2026-12-30");
        Assert.Equal(backup, PcBackup.Find(_dir));
        Assert.Equal(backup, PcBackup.Find(backup));
        Assert.Equal(["Wi-Fi networks and passwords"], PcBackup.ToRestore(backup).Select(p => p.Name));

        Create("KASPAR backup 2026-12-30/Drivers/a/a.inf");
        Assert.Equal(2, PcBackup.ToRestore(backup).Count);
    }

    /// <summary>Copying a backup to a USB stick gives its folder a new time, so only the name tells its age.</summary>
    [Fact]
    public void The_newest_backup_is_the_one_with_the_latest_name()
    {
        // Created in the wrong order, like by a copy.
        foreach (var name in new[] { "2026-12-30 (10)", "2026-12-30 (2)", "2026-12-30", "2026-11-01", "of my old PC" })
        {
            Create($"KASPAR backup {name}/Wi-Fi/Home.xml");
        }
        Assert.Equal("KASPAR backup 2026-12-30 (10)", Path.GetFileName(PcBackup.Find(_dir)));
    }

    [Fact]
    public void Programs_are_offered_after_the_rest_and_only_on_request()
    {
        Create("Wi-Fi/Home.xml");
        File.WriteAllText(Path.Combine(_dir, "winget.json"), WingetTests.Exported);
        var parts = PcBackup.ToRestore(_dir);
        Assert.Equal(["Wi-Fi networks and passwords", "Programs"], parts.Select(p => p.Name));
        Assert.Contains(" 3 program(s)", parts[1].Description);
        Assert.False(parts[1].Suggested);
    }

    [Fact]
    public void Passwords_are_only_saved_when_asked_for()
    {
        var secrets = PcBackup.ToSave(new FakeRegistry()).Where(p => !p.Suggested).Select(p => p.Name);
        Assert.Equal(["Wi-Fi networks and passwords", "BitLocker recovery keys"], secrets);
    }
}
