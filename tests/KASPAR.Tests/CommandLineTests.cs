using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class CommandLineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly StringWriter _output = new();
    private readonly Dictionary<string, TweakState> _states = [];
    private readonly List<ScriptDefinition> _scripts = [];
    private readonly List<ScriptDefinition> _toolChanges = [];
    private string? _obstacle;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private AppliedTweakStore Applied => new(Path.Combine(_dir, "applied.json"));
    private OriginalValueStore Originals => new(Path.Combine(_dir, "originals.json"));
    private HistoryStore History => new(Path.Combine(_dir, "history.json"));

    private void Add(string id, TweakState state, int minBuild = 0, Exception? error = null, bool needsRestart = false)
    {
        void Set(TweakState to)
        {
            if (error is not null) throw error;
            _states[id] = to;
        }
        _states[id] = state;
        _scripts.Add(new ScriptDefinition
        {
            Id = id, Name = $"Tweak {id}", Description = "", Tag = ScriptTag.Safe, MinBuild = minBuild, NeedsRestart = needsRestart,
            Apply = () => Set(TweakState.On), Revert = () => Set(TweakState.Off), Detect = _ => _states[id],
        });
    }

    private int Run(params string[] args) => new CommandLine(
        _scripts, new FakeRegistry(), 19045, _output, () => Applied, () => History, () => Originals, () => _obstacle,
        () => _toolChanges).Execute(args);

    private string Profile(params string[] ids)
    {
        var path = Path.Combine(_dir, "profile.json");
        File.WriteAllText(path, TweakProfile.FromIds(ids).ToJson());
        return path;
    }

    [Theory]
    [InlineData(true, "--apply", "x")]
    [InlineData(true, "--LIST")]
    [InlineData(false)]
    [InlineData(false, "--veloapp-updated", "1.2.3")]
    [InlineData(false, "profile.json")]
    public void Only_known_commands_keep_the_window_closed(bool expected, params string[] args) =>
        Assert.Equal(expected, CommandLine.IsCommand(args));

    [Fact]
    public void Apply_turns_on_what_is_off_and_remembers_it()
    {
        Add("off", TweakState.Off, needsRestart: true);
        Add("on", TweakState.On);
        Add("newer", TweakState.Off, minBuild: WindowsBuild.Windows11);
        Add("other", TweakState.Off);

        Assert.Equal(CommandLine.Done, Run("--apply", Profile("off", "on", "newer", "future")));

        Assert.Equal(TweakState.On, _states["off"]);
        Assert.Equal(TweakState.Off, _states["newer"]);
        Assert.Equal(TweakState.Off, _states["other"]);
        Assert.Contains("Tweak on: already on", _output.ToString());
        Assert.Contains("Tweak newer: skipped, needs Windows 11", _output.ToString());
        Assert.Contains("future: skipped", _output.ToString());
        Assert.Contains("after a restart: Tweak off.", _output.ToString());
        Assert.Equal(["Tweak off"], History.Entries.Select(e => e.Name));
        _states["off"] = _states["on"] = TweakState.Off;
        Assert.Equal(["off"], Applied.FindReverted(_scripts, new FakeRegistry()).Select(r => r.Script.Id));
    }

    [Fact]
    public void A_failed_tweak_does_not_stop_the_others_but_shows_in_the_exit_code()
    {
        Add("bad", TweakState.Off, error: new InvalidOperationException("no luck"));
        Add("good", TweakState.Off);

        Assert.Equal(CommandLine.SomeFailed, Run("--apply", Profile("bad", "good")));

        Assert.Equal(TweakState.On, _states["good"]);
        Assert.Contains("Tweak bad: failed: no luck", _output.ToString());
        Assert.Contains("1 changed, 1 failed", _output.ToString());
    }

    [Fact]
    public void Revert_turns_off_only_what_is_on_and_forgets_it()
    {
        Add("on", TweakState.On);
        Add("off", TweakState.Off);
        Add("other", TweakState.On);
        Applied.Add(["on"], "1");

        Assert.Equal(CommandLine.Done, Run("--revert", Profile("on", "off")));

        Assert.Equal(TweakState.Off, _states["on"]);
        Assert.Equal(TweakState.On, _states["other"]);
        Assert.Equal(["Tweak on"], History.Entries.Select(e => e.Name));
        Assert.Empty(Applied.FindReverted(_scripts, new FakeRegistry()));
    }

    [Fact]
    public void Revert_leaves_a_tweak_that_is_partly_on_and_says_so()
    {
        Add("partial", TweakState.Partial);
        Assert.Equal(CommandLine.SomeFailed, Run("--revert", Profile("partial")));
        Assert.Equal(TweakState.Partial, _states["partial"]);
        Assert.Contains("Tweak partial: left as it is", _output.ToString());
    }

    [Fact]
    public void Reapply_turns_on_only_what_was_turned_on_with_KASPAR()
    {
        Add("reverted", TweakState.Off);
        Add("partial", TweakState.Partial);
        Add("still", TweakState.On);
        Add("never", TweakState.Off);
        Applied.Add(["reverted", "partial", "still"], "1");

        Assert.Equal(CommandLine.Done, Run("--reapply"));

        Assert.Equal(TweakState.On, _states["reverted"]);
        Assert.Equal(TweakState.On, _states["partial"]);
        Assert.Equal(TweakState.Off, _states["never"]);
        Assert.Contains("Tweak reverted: turned on again", _output.ToString());
        Assert.Contains("2 changed, 0 failed", _output.ToString());
        Assert.Equal(["Tweak partial", "Tweak reverted"], History.Entries.Select(e => e.Name).Order());

        Assert.Equal(CommandLine.Done, Run("--reapply"));
        Assert.Contains("still in place", _output.ToString());
    }

    [Fact]
    public void Reapply_changes_nothing_when_there_is_an_obstacle()
    {
        Add("reverted", TweakState.Off);
        Applied.Add(["reverted"], "1");
        _obstacle = "KASPAR is open.";
        Assert.Equal(CommandLine.NotStarted, Run("--reapply"));
        Assert.Equal(TweakState.Off, _states["reverted"]);
    }

    [Fact]
    public void Revert_all_turns_off_only_what_was_turned_on_with_KASPAR()
    {
        Add("on", TweakState.On);
        Add("partial", TweakState.Partial);
        Add("already-off", TweakState.Off);
        Add("own", TweakState.On);
        Applied.Add(["on", "partial", "already-off"], "1");

        Assert.Equal(CommandLine.Done, Run("--revert-all"));

        Assert.Equal(TweakState.Off, _states["on"]);
        Assert.Equal(TweakState.Off, _states["partial"]);
        Assert.Equal(TweakState.On, _states["own"]);
        Assert.Contains("2 changed, 0 failed", _output.ToString());
        Assert.Equal(["Tweak on", "Tweak partial"], History.Entries.Select(e => e.Name).Order());
        Assert.Empty(Applied.FindReverted(_scripts, new FakeRegistry()));

        Assert.Equal(CommandLine.Done, Run("--revert-all"));
        Assert.Contains("Nothing that was changed with KASPAR is left to undo.", _output.ToString());
    }

    [Fact]
    public void Revert_all_also_takes_back_what_the_tools_changed()
    {
        var undone = new List<string>();
        ScriptDefinition Change(string name, Action undo) =>
            new() { Id = name, Name = name, Description = "", Tag = ScriptTag.Safe, Revert = undo };
        _toolChanges.Add(Change("DNS", () => throw new InvalidOperationException("no luck")));
        _toolChanges.Add(Change("Service", () => undone.Add("Service")));

        Assert.Equal(CommandLine.SomeFailed, Run("--revert-all"));

        Assert.Equal(["Service"], undone);
        Assert.Contains("DNS: failed: no luck", _output.ToString());
        Assert.Contains("Service: put back", _output.ToString());
        Assert.Contains("1 changed, 1 failed", _output.ToString());
    }

    [Fact]
    public void Revert_all_goes_on_after_a_failure_and_shows_it_in_the_exit_code()
    {
        Add("bad", TweakState.On, error: new InvalidOperationException("no luck"));
        Add("good", TweakState.On);
        Applied.Add(["bad", "good"], "1");
        Assert.Equal(CommandLine.SomeFailed, Run("--revert-all"));
        Assert.Equal(TweakState.Off, _states["good"]);
        Assert.Contains("Tweak bad: failed: no luck", _output.ToString());
    }

    [Fact]
    public void Revert_all_changes_nothing_when_there_is_an_obstacle()
    {
        Add("on", TweakState.On);
        Applied.Add(["on"], "1");
        _obstacle = "KASPAR is open.";
        Assert.Equal(CommandLine.NotStarted, Run("--revert-all"));
        Assert.Equal(TweakState.On, _states["on"]);
    }

    [Fact]
    public void Nothing_changes_when_there_is_an_obstacle()
    {
        Add("off", TweakState.Off);
        _obstacle = "KASPAR is open.";
        Assert.Equal(CommandLine.NotStarted, Run("--apply", Profile("off")));
        Assert.Equal(TweakState.Off, _states["off"]);
        Assert.Contains(_obstacle, _output.ToString());
    }

    [Fact]
    public void A_preset_works_in_place_of_a_file()
    {
        Add("mouseaccel", TweakState.Off);
        Assert.Equal(CommandLine.Done, Run("--apply", "gaming"));
        Assert.Equal(TweakState.On, _states["mouseaccel"]);
    }

    [Fact]
    public void An_exported_profile_can_be_applied()
    {
        Add("a", TweakState.On);
        Add("b", TweakState.Off);
        var path = Path.Combine(_dir, "export.json");
        Assert.Equal(CommandLine.Done, Run("--export", path));
        _states["a"] = TweakState.Off;
        Assert.Equal(CommandLine.Done, Run("--apply", path));
        Assert.Equal(TweakState.On, _states["a"]);
        Assert.Equal(TweakState.Off, _states["b"]);
    }

    [Fact]
    public void List_shows_ids_and_states()
    {
        Add("a", TweakState.On);
        Add("b", TweakState.Off, minBuild: WindowsBuild.Windows11);
        Assert.Equal(CommandLine.Done, Run("--list"));
        Assert.Matches(@"On +a +Tweak a\r?\nN/A +b +Tweak b", _output.ToString());
    }

    [Theory]
    [InlineData("--apply")]
    [InlineData("--apply", "Power", "user")]
    [InlineData("--apply", "no-such-file.json")]
    [InlineData("--apply", "")]
    [InlineData("--list", "x")]
    [InlineData("--reapply", "x")]
    [InlineData("--revert-all", "x")]
    public void Wrong_use_starts_nothing(params string[] args)
    {
        Assert.Equal(CommandLine.NotStarted, Run(args));
        Assert.NotEmpty(_output.ToString());
    }

    [Fact]
    public void A_file_that_is_no_profile_starts_nothing()
    {
        var path = Path.Combine(_dir, "other.json");
        File.WriteAllText(path, "{}");
        Assert.Equal(CommandLine.NotStarted, Run("--revert", path));
        Assert.Contains("not a KASPAR profile", _output.ToString());
    }
}
