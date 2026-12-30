using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class AppPackagesTests
{
    private static AppPackage App(string id, string? name = null, bool isSystem = false, bool inStartMenu = true) =>
        new($"{id}_1.0.0.0_x64__abc", id, name ?? id, "Publisher", isSystem, inStartMenu);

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
}
