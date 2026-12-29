using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class CountryRegionTests
{
    [Fact]
    public void Shows_the_country_name_in_the_suggestion_list() =>
        Assert.All(CountryRegions.All, c => Assert.Equal(c.Name, c.ToString()));
}
