using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class ScriptRunnerTests
{
    [Fact]
    public async Task A_change_that_only_shows_later_is_a_success_with_a_note()
    {
        var result = await ScriptRunner.RunTweakAsync(() => throw new NotVisibleYetException("Sign out."));
        Assert.True(result.Success);
        Assert.Equal("Sign out.", result.Note);
    }

    [Fact]
    public async Task Other_errors_are_failures_without_a_note()
    {
        var result = await ScriptRunner.RunTweakAsync(() => throw new InvalidOperationException("No."));
        Assert.Equal((false, "No.", null), (result.Success, result.Message, result.Note));
        Assert.True((await ScriptRunner.RunTweakAsync(() => { })).Success);
    }
}
