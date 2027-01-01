using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

[Collection(ChangesWindows.Name)]
public sealed class WindowsServicesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("kaspar").FullName;
    private readonly FakeRegistry _registry = new();
    private readonly List<string> _commands = [];
    private readonly Dictionary<string, int> _exitCodes = [];

    private OriginalValueStore Originals => new(Path.Combine(_dir, "original.json"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static WindowsService Service(string name) => WindowsServices.Known.Single(s => s.Name == name);

    private void Install(string id, int start, bool delayed = false)
    {
        var key = $@"SYSTEM\CurrentControlSet\Services\{id}";
        _registry.Values[(RegistryHive.LocalMachine, key, "Start")] = start;
        _registry.Values[(RegistryHive.LocalMachine, key, "DelayedAutostart")] = delayed ? 1 : 0;
    }

    /// <summary>Stands in for the tools of Windows and changes the registry like sc.exe does.</summary>
    private int Run(string tool, string arguments)
    {
        _commands.Add($"{tool} {arguments}");
        var code = _exitCodes.GetValueOrDefault($"{tool} {arguments}");
        if (code == 0 && arguments.Split(' ') is ["config", var id, "start=", var start])
        {
            Install(id, start switch { "disabled" => 4, "demand" => 3, _ => 2 }, start == "delayed-auto");
        }
        return code;
    }

    private bool Set(string name, bool on) => WindowsServices.Set(Service(name), on, _registry, Originals, Run);

    /// <summary>A longer one is cut off in the window, and with it what the user should know.</summary>
    [Fact]
    public void Descriptions_fit_in_the_window() =>
        Assert.All(WindowsServices.Known, s => Assert.InRange(s.Description.Length, 1, 56));

    [Fact]
    public void Lists_only_what_this_Windows_has()
    {
        Install("DiagTrack", 2);
        Install("Fax", 4);
        Install("XblGameSave", 4);
        Install("XboxNetApiSvc", 3);
        Install("SomethingElse", 2);

        Assert.Equal([("Telemetry", true), ("Xbox", true), ("Fax", false)],
            WindowsServices.List(_registry).Select(s => (s.Service.Name, s.IsOn)));
    }

    [Theory]
    [InlineData(2, false, "auto")]
    [InlineData(2, true, "delayed-auto")]
    [InlineData(3, false, "demand")]
    public void Turning_on_again_brings_back_how_it_started(int start, bool delayed, string word)
    {
        Install("MapsBroker", start, delayed);

        Assert.False(Set("Downloaded Maps", on: false));
        Assert.False(Assert.Single(WindowsServices.List(_registry)).IsOn);
        Assert.Equal(["sc.exe config MapsBroker start= disabled", "net.exe stop MapsBroker /y", "sc.exe stop MapsBroker"], _commands);

        Assert.False(Set("Downloaded Maps", on: true));
        Assert.Equal(word, WindowsServices.CurrentStart(_registry, "MapsBroker"));
        // A manual service is started by Windows when it is needed.
        Assert.Equal(word != "demand", _commands.Contains("sc.exe start MapsBroker"));
        Assert.Null(Originals.Find(@"Service\MapsBroker"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("auto & calc.exe")]
    public void Without_a_usable_saved_start_the_default_of_Windows_is_used(string? saved)
    {
        Install("MapsBroker", 4);
        if (saved is not null)
        {
            Originals.Save(new Dictionary<string, SavedValue?> { [@"Service\MapsBroker"] = new(null, saved) });
        }

        Set("Downloaded Maps", on: true);

        Assert.Equal("sc.exe config MapsBroker start= delayed-auto", _commands[0]);
    }

    [Fact]
    public void A_group_leaves_alone_what_is_off_already_or_missing()
    {
        Install("XblAuthManager", 4);
        Install("XblGameSave", 3);

        Set("Xbox", on: false);

        Assert.All(_commands, c => Assert.Contains("XblGameSave", c));
        Assert.Null(Originals.Find(@"Service\XblAuthManager"));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1062, false)] // it is not running
    [InlineData(1052, true)] // it does not accept the command
    public void A_service_that_does_not_stop_needs_a_restart(int code, bool restart)
    {
        Install("DiagTrack", 2);
        _exitCodes["sc.exe stop DiagTrack"] = code;

        Assert.Equal(restart, Set("Telemetry", on: false));
    }

    [Fact]
    public void A_refused_change_is_an_error_and_stops_nothing()
    {
        Install("DiagTrack", 2);
        _exitCodes["sc.exe config DiagTrack start= disabled"] = 5;

        Assert.Contains("does not allow", Assert.Throws<InvalidOperationException>(() => Set("Telemetry", on: false)).Message);
        Assert.Single(_commands);
    }

    [Fact]
    public void Nothing_changes_if_the_start_cannot_be_saved()
    {
        Install("DiagTrack", 2);
        var file = Path.Combine(_dir, "file");
        File.WriteAllText(file, "");
        // A folder below a file cannot be created.
        var originals = new OriginalValueStore(Path.Combine(file, "original.json"));

        Assert.Throws<IOException>(() => WindowsServices.Set(Service("Telemetry"), false, _registry, originals, Run));
        Assert.Empty(_commands);
    }

    // ─── Real Windows ───────────────────────────────────────────────────────

    [SystemFact]
    public void The_print_service_is_turned_off_and_on_again()
    {
        var registry = new SystemRegistry();
        // Windows does not allow a delayed start for this one.
        Assert.Equal(0, SystemCommand.Run("sc.exe", "config Spooler start= auto", TimeSpan.FromMinutes(1)));
        int RunTool(string tool, string arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(2));

        Assert.False(WindowsServices.Set(Service("Printing"), false, registry, Originals, RunTool));
        Assert.Equal("disabled", WindowsServices.CurrentStart(registry, "Spooler"));
        Assert.False(WindowsServices.List().Single(s => s.Service.Name == "Printing").IsOn);

        Assert.False(WindowsServices.Set(Service("Printing"), true, registry, Originals, RunTool));
        Assert.Equal("auto", WindowsServices.CurrentStart(registry, "Spooler"));
        // 1056: it is running already.
        Assert.Equal(1056, RunTool("sc.exe", "start Spooler"));
    }
}
