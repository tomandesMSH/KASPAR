using KASPAR.Services;
using Xunit;

namespace KASPAR.Tests;

public class SingleInstanceTests
{
    private readonly string _name = $"KASPAR-test-{Guid.NewGuid():N}";

    [Fact]
    public void Only_the_first_one_may_run_and_the_second_shows_its_window()
    {
        using var first = SingleInstance.Claim(_name, () => throw new InvalidOperationException("no other one"), TimeSpan.Zero);
        Assert.NotNull(first);

        var shown = 0;
        Assert.Null(SingleInstance.Claim(_name, () => ++shown > 0, TimeSpan.FromMinutes(1)));
        Assert.Equal(1, shown);
    }

    /// <summary>Closed and started again at once: the old one has no window any more, but still runs for a moment.</summary>
    [Fact]
    public void Waits_for_one_that_is_about_to_end()
    {
        var old = SingleInstance.Claim(_name, () => false, TimeSpan.Zero)!;
        var looks = 0;
        using var next = SingleInstance.Claim(_name, () =>
        {
            if (++looks == 2) old.Dispose();
            return false;
        }, TimeSpan.FromMinutes(1));

        Assert.NotNull(next);
        Assert.Equal(2, looks);
    }

    [Fact]
    public void Gives_up_on_one_that_never_shows_a_window()
    {
        using var first = SingleInstance.Claim(_name, () => false, TimeSpan.Zero);
        Assert.Null(SingleInstance.Claim(_name, () => false, TimeSpan.FromMilliseconds(150)));
    }
}
