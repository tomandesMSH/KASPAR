using KASPAR.Services;
using Windows.Graphics;
using Xunit;

namespace KASPAR.Tests;

public class WindowPlacementTests
{
    [Theory]
    [InlineData(96u, 480, 180, 960, 680)]
    [InlineData(144u, 240, 10, 1440, 1020)]
    [InlineData(192u, 0, 0, 1920, 1040)] // twice the size does not fit, so it fills the work area
    public void Scales_and_centers_within_the_work_area(uint dpi, int x, int y, int width, int height) =>
        Assert.Equal(new RectInt32(x, y, width, height),
            WindowPlacement.CenteredRect(new RectInt32(0, 0, 1920, 1040), 960, 680, dpi));

    [Fact]
    public void Keeps_the_offset_of_a_second_monitor() =>
        Assert.Equal(new RectInt32(-1440, 220, 960, 680),
            WindowPlacement.CenteredRect(new RectInt32(-1920, 40, 1920, 1040), 960, 680, 96));
}
