using System.Xml.Linq;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class AppPackagesTests
{
    private static AppPackage App(string id, string? name = null, bool isSystem = false, bool inStartMenu = true) =>
        new($"{id}_1.0.0.0_x64__abc", id, $"{id}_abc", name ?? id, "Publisher", isSystem, inStartMenu);

    [Fact]
    public void Often_removed_apps_come_first_and_each_part_is_sorted_by_name()
    {
        var apps = AppPackages.Removable(
        [
            App("SomeStudio.Player", "Player"),
            App("Microsoft.BingWeather", "Weather"),
            App("SomeStudio.Editor", "editor"),
            App("king.com.CandyCrushSaga", "Candy Crush Saga"),
        ]);

        Assert.Equal(["Candy Crush Saga", "Weather", "editor", "Player"], apps.Select(a => a.Name));
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]
    [InlineData("Microsoft.SecHealthUI")]
    [InlineData("Microsoft.MicrosoftEdge.Stable")]
    [InlineData("Microsoft.WindowsAppRuntime.1.6")]
    [InlineData("MicrosoftWindows.Client.WebExperience")]
    [InlineData("microsoft.xboxidentityprovider")]
    public void Apps_others_need_are_never_offered(string id) => Assert.Empty(AppPackages.Removable([App(id)]));

    [Fact]
    public void Parts_of_Windows_and_helpers_without_a_window_are_never_offered() =>
        Assert.Empty(AppPackages.Removable(
        [
            App("Microsoft.Windows.ShellExperienceHost", isSystem: true),
            App("Microsoft.HEIFImageExtension", inStartMenu: false),
        ]));

    [Theory]
    [InlineData("Weather", "Weather")]
    [InlineData("", "Some.Id")]
    [InlineData(null, "Some.Id")]
    [InlineData("ms-resource:AppName", "Some.Id")]
    public void An_app_without_a_readable_name_is_shown_with_its_id(string? displayName, string expected) =>
        Assert.Equal(expected, AppPackages.ReadableName(displayName, "Some.Id"));

    [Theory]
    [InlineData("""<Application><VisualElements DisplayName="a" /></Application>""", true)]
    [InlineData("""<Application><VisualElements AppListEntry="default" /></Application>""", true)]
    [InlineData("""<Application><VisualElements AppListEntry="none" /></Application>""", false)]
    [InlineData("""<Application><VisualElements AppListEntry="none" /></Application><Application><VisualElements /></Application>""", true)]
    [InlineData("", false)]
    public void The_manifest_tells_whether_an_app_is_in_the_Start_menu(string applications, bool expected)
    {
        // Real manifests put VisualElements in another namespace than the rest.
        var manifest = XDocument.Parse($"""<Package xmlns="urn:a"><Applications>{applications.Replace("<VisualElements", "<VisualElements xmlns='urn:b'")}</Applications></Package>""");
        Assert.Equal(expected, AppPackages.IsInStartMenu(manifest));
    }

    [Fact]
    public void Removing_for_one_user_names_the_package_and_the_user() =>
        Assert.EndsWith("Remove-AppxPackage -Package 'Some.App_1.0.0.0_x64__abc' -User 'S-1-5-21-1'\"",
            AppPackages.RemoveArguments("Some.App_1.0.0.0_x64__abc", "S-1-5-21-1"));
}
