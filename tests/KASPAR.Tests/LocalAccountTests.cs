using System.Runtime.CompilerServices;
using System.Xml.Linq;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public class LocalAccountTests
{
    [Theory]
    [InlineData("Tom")]
    [InlineData("Jan Nov\u00E1k")]
    [InlineData("exactly twenty chars")]
    public void Accepts_a_normal_name(string name) => Assert.Null(LocalAccountManager.CheckName(name, "MY-PC"));

    [Theory]
    [InlineData("")]
    [InlineData("more than twenty chars")]
    [InlineData("tom@example")]
    [InlineData("a\\b")]
    [InlineData("a\tb")]
    [InlineData("...")]
    [InlineData("my-pc")]
    public void Explains_what_is_wrong_with_a_name(string name) => Assert.NotNull(LocalAccountManager.CheckName(name, "MY-PC"));

    // Windows only reads the part for its own processor, so a change to one of them must not be forgotten in the other.
    [Fact]
    public void Install_script_does_the_same_on_ARM_and_x64()
    {
        XNamespace ns = "urn:schemas-microsoft-com:unattend";
        var byProcessor = XDocument.Load(UnattendPath()).Root!.Elements(ns + "settings")
            .Single(s => (string?)s.Attribute("pass") == "oobeSystem").Elements(ns + "component")
            .ToDictionary(c => (string)c.Attribute("processorArchitecture")!, c =>
            {
                c.DescendantNodes().OfType<XComment>().Remove();
                return string.Concat(c.Nodes());
            });
        Assert.Equal(["amd64", "arm64"], byProcessor.Keys.Order());
        Assert.Equal(byProcessor["amd64"], byProcessor["arm64"]);
    }

    private static string UnattendPath([CallerFilePath] string thisFile = "") => Path.Combine(
        Path.GetDirectoryName(thisFile)!, "..", "..", "scripts", "LocalAccountDuringInstallation", "unattend.xml");
}
