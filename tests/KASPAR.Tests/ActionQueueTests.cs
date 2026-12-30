using KASPAR.Services;
using Xunit;

namespace KASPAR.Tests;

public sealed class ActionQueueTests
{
    private readonly List<string> _log = [];
    private readonly ActionQueue _queue;
    private bool _dialogOpen;

    public ActionQueueTests() => _queue = new(() => _dialogOpen, ex => _log.Add(ex.Message));

    /// <summary>An action that goes on until the returned source is completed.</summary>
    private (Task Done, TaskCompletionSource Finish) Start(string key)
    {
        var finish = new TaskCompletionSource();
        var done = _queue.RunAsync(key, async () =>
        {
            _log.Add($"{key} starts");
            await finish.Task;
            _log.Add($"{key} ends");
        });
        return (done, finish);
    }

    [Fact]
    public async Task Actions_wait_for_each_other_in_order()
    {
        var a = Start("a");
        var b = Start("b");
        var c = Start("c");
        Assert.Equal(["a starts"], _log);

        c.Finish.SetResult();
        b.Finish.SetResult();
        a.Finish.SetResult();
        await Task.WhenAll(a.Done, b.Done, c.Done);
        Assert.Equal(["a starts", "a ends", "b starts", "b ends", "c starts", "c ends"], _log);
    }

    [Fact]
    public async Task A_double_click_counts_once()
    {
        var first = Start("a");
        var second = Start("a");
        Assert.True(second.Done.IsCompleted);

        first.Finish.SetResult();
        await first.Done;
        Assert.Equal(["a starts", "a ends"], _log);
    }

    [Fact]
    public async Task A_double_click_counts_once_while_another_action_runs()
    {
        var other = Start("other");
        var first = Start("a");
        Assert.True(Start("a").Done.IsCompleted);

        first.Finish.SetResult();
        other.Finish.SetResult();
        await Task.WhenAll(first.Done, other.Done);
        Assert.Equal(["other starts", "other ends", "a starts", "a ends"], _log);
    }

    [Fact]
    public async Task A_click_while_the_dialog_closes_is_kept()
    {
        var first = Start("a");
        _dialogOpen = true;
        var second = Start("a");
        Assert.False(second.Done.IsCompleted);

        first.Finish.SetResult();
        second.Finish.SetResult();
        await Task.WhenAll(first.Done, second.Done);
        Assert.Equal(["a starts", "a ends", "a starts", "a ends"], _log);
    }

    [Fact]
    public async Task An_error_is_reported_and_does_not_stop_the_next_action()
    {
        await _queue.RunAsync("a", () => throw new InvalidOperationException("at once"));
        await _queue.RunAsync("a", async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("later");
        });
        var next = Start("a");
        next.Finish.SetResult();
        await next.Done;
        Assert.Equal(["at once", "later", "a starts", "a ends"], _log);
    }
}
