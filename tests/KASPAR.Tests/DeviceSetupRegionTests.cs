using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class DeviceSetupRegionTests : IDisposable
{
    private const string Geo = @"Control Panel\International\Geo";
    private static readonly (RegistryHive, string, string) DeviceRegion = (RegistryHive.LocalMachine,
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion", "DeviceRegion");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly FakeRegistry _registry = new();

    /// <summary>A new instance each time, like after a restart of the app.</summary>
    private OriginalValueStore Store() => new(Path.Combine(_dir, "original.json"));

    private static CountryRegion Country(string name) => CountryRegions.All.Single(c => c.Name == name);

    private string? Earlier => DeviceSetupRegionManager.Earlier(_registry, Store())?.Name;

    private void UserSets(string name) => _registry.WriteValue(RegistryHive.CurrentUser, Geo, "Name", Country(name).Abbreviation);

    private void Choose(string name) => Assert.True(DeviceSetupRegionManager.Apply(Country(name), _registry, Store()));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Writes_the_region_the_way_Windows_does()
    {
        _registry.Values[DeviceRegion] = 244;
        Choose("Ireland");
        Assert.Equal("IE", _registry.Values[(RegistryHive.CurrentUser, Geo, "Name")]);
        Assert.Equal("68", _registry.Values[(RegistryHive.CurrentUser, Geo, "Nation")]);
        Assert.DoesNotContain(DeviceRegion, _registry.Values.Keys);
    }

    [Fact]
    public void Remembers_the_users_own_region_and_not_the_one_in_between()
    {
        UserSets("Czech Republic");
        Assert.Null(Earlier);
        Choose("Ireland");
        Choose("Germany");
        Assert.Equal("Czech Republic", Earlier);

        Choose("Czech Republic");
        Assert.Equal("Czech Republic", DeviceSetupRegionManager.Current(_registry)?.Name);
        Assert.Null(Earlier);
    }

    [Fact]
    public void Forgets_the_earlier_region_once_the_user_changes_it_in_Windows()
    {
        UserSets("Czech Republic");
        Choose("Ireland");
        UserSets("France");
        Assert.Null(Earlier);
        Choose("Ireland");
        Assert.Equal("France", Earlier);
    }

    [Fact]
    public void Works_on_a_PC_without_a_region()
    {
        Assert.Null(DeviceSetupRegionManager.Current(_registry));
        Choose("Ireland");
        Assert.Null(Earlier);
    }

    [Fact]
    public void Every_region_can_be_told_apart() =>
        Assert.Equal(CountryRegions.All.Count, CountryRegions.All.Select(c => c.Abbreviation).Distinct().Count());
}
