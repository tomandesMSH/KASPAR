using System.Xml.Linq;
using Windows.ApplicationModel;
using Windows.Foundation;
using Windows.Management.Deployment;
using Windows.Storage.Streams;

namespace KASPAR.Services.Tweaks;

/// <param name="Id">The package name, for example Microsoft.BingWeather.</param>
/// <param name="Family">The same for every version of the app, for example Microsoft.BingWeather_8wekyb3d8bbwe.</param>
/// <param name="IsSystem">Signed as a part of Windows, which refuses to remove it.</param>
/// <param name="InStartMenu">False for helpers without a window, such as video codecs and language packs.</param>
internal sealed record AppPackage(string FullName, string Id, string Family, string Name, string Publisher, bool IsSystem, bool InStartMenu)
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

    /// <summary>Empty stands for the account KASPAR runs as.</summary>
    private static string UserSid => SignedInUser.Other?.Sid ?? "";

    /// <summary>The account whose apps are listed and removed.</summary>
    public static string UserName => SignedInUser.Other is { Sid: not null } other ? other.Name : Environment.UserName;

    /// <summary>The apps of the user whose settings KASPAR changes that can be removed.</summary>
    public static Task<IReadOnlyList<AppPackage>> ListAsync() => Task.Run(async () =>
    {
        var packages = new List<AppPackage>();
        foreach (var package in new PackageManager().FindPackagesForUserWithPackageTypes(UserSid, PackageTypes.Main))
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
                .FindPackagesForUserWithPackageTypes(UserSid, family, PackageTypes.Main).FirstOrDefault();
            return package is null ? null : (ReadableName(package.DisplayName, package.Id.Name), PublisherOf(package));
        }
        catch (Exception)
        {
            // Half installed or being updated, as in ListAsync. The part before the last _ is the package name.
            return (family.LastIndexOf('_') is > 0 and var end ? family[..end] : family, "");
        }
    }

    /// <summary>The folder with the files of an app of the account KASPAR runs as, or null if it is not installed.</summary>
    public static string? InstallFolder(string family)
    {
        try
        {
            return new PackageManager().FindPackagesForUserWithPackageTypes("", family, PackageTypes.Main)
                .FirstOrDefault()?.InstalledLocation.Path;
        }
        catch (Exception)
        {
            return null; // Half installed or being updated, as in ListAsync.
        }
    }

    /// <summary>Removes the app with its settings and data for the user whose settings KASPAR changes.</summary>
    public static Task RemoveAsync(AppPackage app) => UserSid is { Length: > 0 } sid
        ? Task.Run(() => RemoveForUser(app, sid))
        : RemoveAsync(app.FullName, RemovalOptions.None);

    /// <summary>
    /// Removes the app with its settings and data for every account, and stops Windows from installing it for new ones.
    /// </summary>
    public static Task RemoveForEveryoneAsync(AppPackage app) => Task.Run(async () =>
    {
        var manager = new PackageManager();
        // First, or an account that signs in for the first time meanwhile would get the app again.
        await DeprovisionAsync(manager, app.Family);

        // Accounts can have different versions. An app that came as a bundle has to be removed as one.
        var installed = manager.FindPackagesWithPackageTypes(app.Family, PackageTypes.Bundle).Select(p => p.Id.FullName).ToList();
        if (installed.Count == 0)
        {
            installed = manager.FindPackagesWithPackageTypes(app.Family, PackageTypes.Main).Select(p => p.Id.FullName)
                .Where(name => manager.FindUsers(name).Any(u => u.InstallState == PackageInstallState.Installed)).ToList();
        }
        foreach (var fullName in installed.Distinct())
        {
            await RemoveAsync(fullName, RemovalOptions.RemoveForAllUsers);
        }
        ThrowIfInstalled(manager, app, UserSid);
    });

    private static async Task DeprovisionAsync(PackageManager manager, string family)
    {
        const int canListProvisioned = 19041; // Windows 10 2004
        var isKnown = WindowsBuild.Number >= canListProvisioned;
        if (isKnown && !manager.FindProvisionedPackages().Any(p => p.Id.FamilyName == family))
        {
            return;
        }
        var result = await manager.DeprovisionPackageForAllUsersAsync(family);
        // An older Windows cannot tell whether new accounts get the app at all, so there an error may mean nothing.
        if (isKnown)
        {
            ThrowIfFailed(result);
        }
    }

    /// <summary>The functions of Windows for apps only know this account and everybody; PowerShell can also name one user.</summary>
    internal static void RemoveForUser(AppPackage app, string sid)
    {
        var exitCode = SystemCommand.Run(@"WindowsPowerShell\v1.0\powershell.exe", RemoveArguments(app.FullName, sid), TimeSpan.FromMinutes(5));
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Windows could not remove it for {UserName} (code {exitCode}).");
        }
        ThrowIfInstalled(new PackageManager(), app, sid);
    }

    /// <summary>Neither value can contain a quote: Windows only allows letters, digits and . - _ ~ in them.</summary>
    internal static string RemoveArguments(string fullName, string sid) =>
        "-NoProfile -NonInteractive -Command \"$ErrorActionPreference = 'Stop'; "
        // Named with its folder, because KASPAR started from PowerShell 7 would find a module that does not work here.
        + @"Import-Module $PSHOME\Modules\Appx; "
        + $"Remove-AppxPackage -Package '{fullName}' -User '{sid}'\"";

    private static void ThrowIfInstalled(PackageManager manager, AppPackage app, string sid)
    {
        if (manager.FindPackagesForUserWithPackageTypes(sid, app.Family, PackageTypes.Main).Any())
        {
            throw new InvalidOperationException("Windows reported no error, but the app is still installed.");
        }
    }

    private static async Task RemoveAsync(string fullName, RemovalOptions options) =>
        ThrowIfFailed(await new PackageManager().RemovePackageAsync(fullName, options));

    private static void ThrowIfFailed(DeploymentResult result)
    {
        if (result.ExtendedErrorCode is { } error)
        {
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.ErrorText) ? error.Message : result.ErrorText.Trim(), error);
        }
    }

    private static async Task<AppPackage> ReadAsync(Package package) => new(
        package.Id.FullName,
        package.Id.Name,
        package.Id.FamilyName,
        ReadableName(package.DisplayName, package.Id.Name),
        PublisherOf(package),
        package.SignatureKind == PackageSignatureKind.System,
        // Windows only knows the Start menu of this account, so for another one the app itself has to tell.
        UserSid.Length == 0
            ? (await package.GetAppListEntriesAsync()).Count > 0
            : IsInStartMenu(XDocument.Load(Path.Combine(package.InstalledLocation.Path, "AppxManifest.xml"))))
    {
        Logo = async () => await package.GetLogoAsRandomAccessStreamReference(new Size(32, 32)).OpenReadAsync(),
    };

    /// <summary>Whether the package has a program that does not hide itself from the Start menu.</summary>
    internal static bool IsInStartMenu(XDocument manifest) => manifest.Descendants()
        .Where(e => e.Name.LocalName == "Application")
        .SelectMany(e => e.Elements())
        .Any(e => e.Name.LocalName == "VisualElements" && (string?)e.Attribute("AppListEntry") != "none");

    internal static string PublisherOf(Package package) =>
        package.PublisherDisplayName is { Length: > 0 } publisher && !IsResource(publisher) ? publisher : "";

    /// <summary>Windows returns nothing or the raw resource link if the app's language files are missing.</summary>
    internal static string ReadableName(string? displayName, string id) =>
        string.IsNullOrWhiteSpace(displayName) || IsResource(displayName) ? id : displayName.Trim();

    private static bool IsResource(string text) => text.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase);
}
