using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class PowerPlanTests
{
    [Fact]
    public void Finds_the_plans_of_Windows_that_are_missing()
    {
        var balanced = new PowerPlanInfo(new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), "Ausbalanciert", IsActive: true);
        var own = new PowerPlanInfo(Guid.NewGuid(), "High performance", IsActive: false); // only the name of a Windows plan
        Assert.Equal([BasePowerPlan.PowerSaver, BasePowerPlan.HighPerformance, BasePowerPlan.UltimatePerformance],
            PowerPlanManager.Missing([balanced, own]));
        Assert.True(PowerPlanManager.IsBuiltIn(balanced.Guid));
        Assert.False(PowerPlanManager.IsBuiltIn(own.Guid));
    }
}
