using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.Management.Deployment;
using Windows.Storage.Streams;

namespace KASPAR.Services.Tweaks;

/// <param name="Id">The package name, for example Microsoft.BingWeather.</param>
/// <param name="IsSystem">Signed as a part of Windows, which refuses to remove it.</param>
/// <param name="InStartMenu">False for helpers without a window, such as video codecs and language packs.</param>
internal sealed record AppPackage(string FullName, string Id, string Name, string Publisher, bool IsSystem, bool InStartMenu)
{
    /// <summary>Loads the app's own icon; null if it has none that can be read.</summary>
    public Func<Task<IRandomAccessStream?>>? Logo { get; init; }

    /// <summary>One of the apps that come with Windows or with a new PC and that many people never open.</summary>
    public bool OftenRemoved => AppPackages.IsOftenRemoved(Id);
}

/// <summary>Lists and removes packaged apps: those that come with Windows and those from the Microsoft Store.</summary>
internal static class AppPackages
{
    private static readonly HashSet<string> OftenRemoved = new(StringComparer.OrdinalIgnoreCase)
    {
        "7EE7776C.LinkedInforWindows",
        "Clipchamp.Clipchamp",
        "Microsoft.3DBuilder",
        "Microsoft.BingNews",
        "Microsoft.BingSearch",
        "Microsoft.BingWeather",
        "Microsoft.Copilot",
        "Microsoft.GetHelp",
        "Microsoft.Getstarted",
        "Microsoft.Microsoft3DViewer",
        "Microsoft.MicrosoftOfficeHub",
        "Microsoft.MicrosoftSolitaireCollection",
        "Microsoft.MixedReality.Portal",
        "Microsoft.OutlookForWindows",
        "Microsoft.People",
        "Microsoft.PowerAutomateDesktop",
        "Microsoft.SkypeApp",
        "Microsoft.Todos",
        "Microsoft.Windows.DevHome",
        "Microsoft.WindowsFeedbackHub",
        "Microsoft.WindowsMaps",
        "Microsoft.ZuneVideo",
        "MicrosoftCorporationII.MicrosoftFamily",
        "MicrosoftTeams",
        "MSTeams",
    };

    /// <summary>Starts of package names other programs or Windows itself need. Without the Store nothing could be put back.</summary>
    private static readonly string[] Needed =
    [
        "Microsoft.WindowsStore",
        "Microsoft.StorePurchaseApp",
        "Microsoft.DesktopAppInstaller",
        "Microsoft.Winget",
        "Microsoft.SecHealthUI",
        "Microsoft.MicrosoftEdge",
        "Microsoft.XboxIdentityProvider",
        "Microsoft.LanguageExperiencePack",
        "Microsoft.WindowsAppRuntime",
        "MicrosoftCorporationII.WinAppRuntime",
        "MicrosoftWindows.",
    ];

    public static bool IsOftenRemoved(string id) =>
        OftenRemoved.Contains(id) || id.StartsWith("king.com.", StringComparison.OrdinalIgnoreCase);

    /// <summary>The apps to offer: the often removed ones first, then the rest, each by name.</summary>
    internal static IReadOnlyList<AppPackage> Removable(IEnumerable<AppPackage> packages) => packages
        .Where(p => !p.IsSystem && p.InStartMenu && !Needed.Any(n => p.Id.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(p => p.OftenRemoved)
        .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    /// <summary>The apps of the account KASPAR runs as that can be removed.</summary>
    public static Task<IReadOnlyList<AppPackage>> ListAsync() => Task.Run(async () =>
    {
        var packages = new List<AppPackage>();
        foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes("", PackageTypes.Main))
        {
            try
            {
                packages.Add(await ReadAsync(package));
            }
            catch (Exception)
            {
                // Half installed or being updated. Windows reports that with many kinds of errors; the others still count.
            }
        }
        return Removable(packages);
    });

    /// <summary>Name and publisher of an app of the user whose settings KASPAR changes, or null if it is not installed.</summary>
    public static (string Name, string Publisher)? FindByFamily(string family)
    {
        try
        {
            var package = new PackageManager()
                .FindPackagesForUserWithPackageTypes(SignedInUser.Other?.Sid ?? "", family, PackageTypes.Main).FirstOrDefault();
            return package is null ? null : (ReadableName(package.DisplayName, package.Id.Name), PublisherOf(package));
        }
        catch (Exception)
        {
            // Half installed or being updated, as in ListAsync. The part before the last _ is the package name.
            return (family.LastIndexOf('_') is > 0 and var end ? family[..end] : family, "");
        }
    }

    /// <summary>Removes the app with its settings and data for the account KASPAR runs as.</summary>
    public static async Task RemoveAsync(AppPackage app)
    {
        var result = await new PackageManager().RemovePackageAsync(app.FullName);
        if (result.ExtendedErrorCode is { } error)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorText) ? error.Message : result.ErrorText.Trim(), error);
        }
    }

    private static async Task<AppPackage> ReadAsync(Package package) => new(
        package.Id.FullName,
        package.Id.Name,
        ReadableName(package.DisplayName, package.Id.Name),
        PublisherOf(package),
        package.SignatureKind == PackageSignatureKind.System,
        (await package.GetAppListEntriesAsync()).Count > 0)
    {
        Logo = async () => await package.GetLogoAsRandomAccessStreamReference(new Size(32, 32)).OpenReadAsync(),
    };

    internal static string PublisherOf(Package package) =>
        package.PublisherDisplayName is { Length: > 0 } publisher && !IsResource(publisher) ? publisher : "";

    /// <summary>Windows returns nothing or the raw resource link if the app's language files are missing.</summary>
    internal static string ReadableName(string? displayName, string id) =>
        string.IsNullOrWhiteSpace(displayName) || IsResource(displayName) ? id : displayName.Trim();

    private static bool IsResource(string text) => text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase);
}
