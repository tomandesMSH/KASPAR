using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// Changes the user region and (if elevated) the device setup region (replaces DeviceSetupRegion.exe,
/// which read scripts/WindowsCountryListFixed.xlsx at runtime and wrote these same values via winreg).
/// </summary>
internal static class DeviceSetupRegionManager
{
    private const string UserGeoPath = @"Control Panel\International\Geo";
    private const string DeviceRegionPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Control Panel\DeviceRegion";

    private const string EarlierId = @"DeviceSetupRegion\Earlier", ChosenId = @"DeviceSetupRegion\Chosen";

    /// <summary>The user region now, or null if Windows has none or one that is not in the list.</summary>
    public static CountryRegion? Current(IRegistryReader registry) =>
        Find(registry.ReadValue(RegistryHive.CurrentUser, UserGeoPath, "Name") as string);

    /// <summary>The region from before KASPAR changed it, or null if it did not or the region was changed elsewhere since.</summary>
    public static CountryRegion? Earlier(IRegistryReader registry, OriginalValueStore originals) =>
        Current(registry) is { } current && originals.Find(ChosenId)?.Text == current.Abbreviation
            ? Find(originals.Find(EarlierId)?.Text)
            : null;

    private static CountryRegion? Find(string? abbreviation) => CountryRegions.All.Cast<CountryRegion?>()
        .FirstOrDefault(c => c!.Value.Abbreviation.Equals(abbreviation, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns false if only the user region was changed, because the device setup region needs admin rights.</summary>
    public static bool Apply(CountryRegion country) => Apply(country, new SystemRegistry(), OriginalValueStore.Default);

    internal static bool Apply(CountryRegion country, IRegistry registry, OriginalValueStore originals)
    {
        // Choosing a second country must not replace the user's own with the first one.
        var earlier = Earlier(registry, originals) ?? Current(registry);
        var remember = earlier is { } own && own != country;
        originals.Save(new Dictionary<string, SavedValue?>
        {
            [EarlierId] = remember ? new(null, earlier!.Value.Abbreviation) : null,
            [ChosenId] = remember ? new(null, country.Abbreviation) : null,
        });

        // Windows stores both values as strings, even though Nation is numeric.
        registry.WriteValue(RegistryHive.CurrentUser, UserGeoPath, "Name", country.Abbreviation);
        registry.WriteValue(RegistryHive.CurrentUser, UserGeoPath, "Nation", country.NationId.ToString());

        try
        {
            registry.DeleteValue(RegistryHive.LocalMachine, DeviceRegionPath, "DeviceRegion");
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
