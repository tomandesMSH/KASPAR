using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class TweakProfileTests
{
    private int _applied;

    private ScriptDefinition Script(string id, TweakState state, bool detectable = true) => new()
    {
        Id = id, Name = id, Description = "", Tag = ScriptTag.Safe,
        Apply = () => _applied++, Detect = detectable ? _ => state : null,
    };

    [Fact]
    public void Exports_only_tweaks_that_are_on()
    {
        var json = TweakProfile.FromCurrentState([Script("on", TweakState.On), Script("off", TweakState.Off),
            Script("partial", TweakState.Partial), Script("unknown", TweakState.Unknown)], new FakeRegistry()).ToJson();

        Assert.Contains("\"format\": \"kaspar-profile\"", json);
        Assert.Equal(["on"], TweakProfile.Parse(json).Tweaks);
    }

    [Fact]
    public void Plan_sorts_tweaks_and_changes_nothing()
    {
        var profile = TweakProfile.Parse(
            """{"format":"kaspar-profile","version":1,"tweaks":["on","off","off","partial","mic","from-the-future"]}""");
        var plan = profile.Plan([Script("on", TweakState.On), Script("off", TweakState.Off), Script("partial", TweakState.Partial),
            Script("mic", TweakState.Unknown, detectable: false), Script("not-in-profile", TweakState.Off)], new FakeRegistry());

        Assert.Equal(["off", "partial"], plan.ToTurnOn.Select(t => t.Script.Id));
        Assert.Equal(["on"], plan.AlreadyOn.Select(t => t.Script.Id));
        Assert.Equal(["mic", "from-the-future"], plan.Unsupported);
        Assert.Equal(0, _applied);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"endtask":"26100.1"}""")]
    [InlineData("""{"format":"kaspar-profile","version":1}""")]
    [InlineData("""{"format":"kaspar-profile","version":1,"tweaks":[null]}""")]
    [InlineData("""{"format":"kaspar-profile","version":1,"tweaks":"endtask"}""")]
    public void Rejects_files_that_are_not_profiles(string json) =>
        Assert.Contains("not a KASPAR profile", Assert.Throws<FormatException>(() => TweakProfile.Parse(json)).Message);

    [Fact]
    public void Rejects_newer_profiles() =>
        Assert.Contains("newer", Assert.Throws<FormatException>(
            () => TweakProfile.Parse("""{"format":"kaspar-profile","version":2,"tweaks":[]}""")).Message);
}
