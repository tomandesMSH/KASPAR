using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class RevertCheckTests : IDisposable
{
    private const string Exe = @"C:\Users\me\AppData\Local\KASPAR\current\KASPAR.exe";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeRegistry _registry = new();
    private readonly Dictionary<string, TweakState> _states = [];
    private readonly List<string> _messages = [];
    private bool _answer;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private object? Entry => _registry.ReadValue(RegistryHive.CurrentUser, StartupApps.RunKey, "KASPAR");
    private string AppliedPath => Path.Combine(_dir, "applied.json");
    private string ReportedPath => Path.Combine(_dir, "sub", "reported.txt");

    private void TurnOnTweak(string id, string build = "100.1")
    {
        new AppliedTweakStore(AppliedPath).Add([id], build);
        _states[id] = TweakState.On;
    }

    /// <summary>One sign-in. Returns whether KASPAR would be opened.</summary>
    private bool SignIn() => RevertCheck.Check(
        _states.Keys.Select(id => new ScriptDefinition
        {
            Id = id, Name = $"Tweak {id}", Description = "", Tag = ScriptTag.Safe, Apply = () => { }, Detect = _ => _states[id],
        }).ToList(),
        _registry, new AppliedTweakStore(AppliedPath), ReportedPath, message =>
        {
            _messages.Add(message);
            return _answer;
        });

    [Fact]
    public void Turning_it_on_and_off_leaves_nothing_behind()
    {
        Assert.False(RevertCheck.IsOn(_registry));
        RevertCheck.TurnOn(_registry, Exe);
        Assert.True(RevertCheck.IsOn(_registry));
        Assert.Equal($"\"{Exe}\" --check-reverted", Entry);
        RevertCheck.TurnOff(_registry);
        Assert.False(RevertCheck.IsOn(_registry));
        Assert.Empty(_registry.Values);
    }

    [Fact]
    public void An_entry_that_task_manager_turned_off_counts_as_off_and_can_be_turned_on_again()
    {
        RevertCheck.TurnOn(_registry, Exe);
        _registry.WriteValue(RegistryHive.CurrentUser, Approved, "KASPAR", new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
        Assert.False(RevertCheck.IsOn(_registry));
        RevertCheck.TurnOn(_registry, Exe);
        Assert.True(RevertCheck.IsOn(_registry));
        RevertCheck.TurnOff(_registry);
        Assert.Empty(_registry.Values);
    }

    [Fact]
    public void The_entry_follows_a_moved_program_but_is_never_added()
    {
        RevertCheck.Repair(_registry, Exe, _ => false);
        Assert.Null(Entry);

        RevertCheck.TurnOn(_registry, @"D:\old place\KASPAR.exe");
        RevertCheck.Repair(_registry, Exe, path => path == @"D:\old place\KASPAR.exe");
        Assert.Equal("\"D:\\old place\\KASPAR.exe\" --check-reverted", Entry);
        RevertCheck.Repair(_registry, Exe, _ => false);
        Assert.Equal($"\"{Exe}\" --check-reverted", Entry);
    }

    [Fact]
    public void Says_nothing_while_every_tweak_is_in_place()
    {
        Assert.False(SignIn());
        TurnOnTweak("a");
        _states["never turned on"] = TweakState.Off;
        Assert.False(SignIn());
        Assert.Empty(_messages);
    }

    [Fact]
    public void Says_once_what_was_reverted()
    {
        TurnOnTweak("a");
        TurnOnTweak("b");
        _states["a"] = TweakState.Off;
        _answer = true;
        Assert.True(SignIn());
        Assert.Contains("Tweak a", Assert.Single(_messages));
        Assert.DoesNotContain("Tweak b", _messages[0]);
        Assert.Contains("turn it on again", _messages[0]);

        Assert.False(SignIn());
        Assert.Single(_messages);

        _states["b"] = TweakState.Partial;
        _answer = false;
        Assert.False(SignIn());
        Assert.Contains("2 tweaks", _messages[1]);
        Assert.Contains("turn them on again", _messages[1]);
    }

    [Theory]
    [InlineData("100.1", true)] // seen in place in between
    [InlineData("101.1", false)] // reverted by the very next update, before another sign-in
    public void Says_it_again_after_the_tweak_was_turned_on_again(string build, bool signInBetween)
    {
        TurnOnTweak("a");
        _states["a"] = TweakState.Off;
        SignIn();
        TurnOnTweak("a", build);
        if (signInBetween) SignIn();
        _states["a"] = TweakState.Off;
        SignIn();
        Assert.Equal(2, _messages.Count);
    }

    [Fact]
    public void A_long_list_is_cut()
    {
        for (var i = 0; i < 13; i++)
        {
            TurnOnTweak($"t{i}");
            _states[$"t{i}"] = TweakState.Off;
        }
        SignIn();
        Assert.Contains("13 tweaks", _messages[0]);
        Assert.Contains("and 3 more", _messages[0]);
        Assert.DoesNotContain("Tweak t10", _messages[0]);
    }

    [Fact]
    public void The_argument_is_no_console_command() => Assert.False(CommandLine.IsCommand([RevertCheck.Argument]));
}
