using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class CountryRegionTests
{
    [Fact]
    public void Shows_the_country_name_in_the_suggestion_list() =>
        Assert.All(CountryRegions.All, c => Assert.Equal(c.Name, c.ToString()));

    [Theory]
    [InlineData("aland i", "Åland Islands")]
    [InlineData("cote d", "Côte d'Ivoire")]
    [InlineData("Curacao", "Curaçao")]
    [InlineData("REUNION", "Réunion")]
    [InlineData("Réunion", "Réunion")]
    [InlineData("Barthelemy", "Saint Barthélemy")]
    [InlineData("Sao Tome and Principe", "São Tomé and Príncipe")]
    [InlineData(" turkiye ", "Türkiye")]
    public void Finds_a_country_without_typing_its_accents(string query, string name) =>
        Assert.Equal(name, Assert.Single(CountryRegions.Search(query)).Name);

    [Fact]
    public void Every_country_can_be_found_with_plain_letters() =>
        Assert.All(CountryRegions.All, c => Assert.True(
            c.Name.All(char.IsAscii) || CountryRegions.Search(PlainName(c.Name)).Contains(c), c.Name));

    [Fact]
    public void Lists_names_that_start_with_the_query_first() =>
        Assert.Equal(["Oman", "Romania"], CountryRegions.Search("oman").Select(c => c.Name));

    // Decomposes the letters, so an accent missing from the app's own list fails the test.
    private static string PlainName(string name) => string.Concat(name.Normalize(System.Text.NormalizationForm.FormD)
        .Where(ch => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark));
}
