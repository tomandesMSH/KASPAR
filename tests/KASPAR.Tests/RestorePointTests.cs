using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class RestorePointTests
{
    [Theory]
    [InlineData("WinNT", 0, null, RestorePointObstacle.TurnedOff)]
    [InlineData("WinNT", 1, null, RestorePointObstacle.None)]
    [InlineData("WinNT", null, null, RestorePointObstacle.None)] // not known, so just try
    [InlineData("WinNT", 0, 1, RestorePointObstacle.BlockedByPolicy)]
    [InlineData("WinNT", 0, 0, RestorePointObstacle.TurnedOff)]
    [InlineData("ServerNT", 0, null, RestorePointObstacle.None)]
    public void Knows_why_there_can_be_no_restore_point(string product, int? interval, int? policy, object expected)
    {
        var registry = new FakeRegistry();
        void Set(string path, string name, object? value)
        {
            if (value is not null) registry.Values[(RegistryHive.LocalMachine, path, name)] = value;
        }
        Set(@"SYSTEM\CurrentControlSet\Control\ProductOptions", "ProductType", product);
        Set(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", "RPSessionInterval", interval);
        Set(@"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore", "DisableSR", policy);

        Assert.Equal(expected, RestorePoint.Obstacle(registry));
    }

    [Fact]
    public void A_registry_that_cannot_be_read_is_no_obstacle() =>
        Assert.Equal(RestorePointObstacle.None, RestorePoint.Obstacle(new FakeRegistry { Error = new UnauthorizedAccessException() }));
}
