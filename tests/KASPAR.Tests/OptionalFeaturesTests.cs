using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

[Collection(ChangesWindows.Name)]
public sealed class OptionalFeaturesTests
{
    private const string Output = """

        Deployment Image Servicing and Management tool
        Version: 10.0.26100.1150

        Image Version: 10.0.26100.1742

        Features listing for package : Microsoft-Windows-Foundation-Package~31bf3856ad364e35~amd64~~10.0.26100.1

        Feature Name : SomethingUnknown
        State : Enabled

        Feature Name : TelnetClient
        State : Disabled

        Feature Name : NetFx3
        State : Disabled with Payload Removed

        Feature Name : SMB1Protocol
        State : Disable Pending

        Feature Name : VirtualMachinePlatform
        State : Enable Pending

        Feature Name : Recall
        State : Enabled

        The operation completed successfully.
        """;

    private static OptionalFeature Feature(string id) => OptionalFeatures.Known.Single(f => f.Id == id);

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Lists_the_known_features_this_Windows_has(string newLine)
    {
        var features = OptionalFeatures.Parse(Output.ReplaceLineEndings(newLine));
        Assert.Equal(
            [
                new FeatureState(Feature("NetFx3"), IsOn: false, IsPending: false),
                new FeatureState(Feature("VirtualMachinePlatform"), IsOn: true, IsPending: true),
                new FeatureState(Feature("Recall"), IsOn: true, IsPending: false),
                new FeatureState(Feature("TelnetClient"), IsOn: false, IsPending: false),
                new FeatureState(Feature("SMB1Protocol"), IsOn: false, IsPending: true),
            ],
            features);
    }

    [Fact]
    public void Only_the_client_of_SMB_1_is_turned_on_but_all_of_it_is_turned_off()
    {
        Assert.Equal("/Online /Enable-Feature /FeatureName:SMB1Protocol-Client /All /NoRestart",
            OptionalFeatures.Arguments(Feature("SMB1Protocol"), on: true));
        Assert.Equal("/Online /Disable-Feature /FeatureName:SMB1Protocol /NoRestart",
            OptionalFeatures.Arguments(Feature("SMB1Protocol"), on: false));
    }

    /// <summary>The ids go into a command line that runs as administrator.</summary>
    [Fact]
    public void Ids_are_plain_and_used_once()
    {
        Assert.All(OptionalFeatures.Known, f => Assert.Matches("^[A-Za-z0-9-]+$", f.Id + f.TurnOnId));
        Assert.Equal(OptionalFeatures.Known.Count, OptionalFeatures.Known.DistinctBy(f => f.Id).Count());
        Assert.Equal(OptionalFeatures.Known.Count, OptionalFeatures.Known.DistinctBy(f => f.Name).Count());
    }

    [Theory]
    [InlineData(unchecked((int)0x800F081F), "could not download")]
    [InlineData(740, "administrator")]
    [InlineData(unchecked((int)0x800F080C), "0x800F080C")]
    public void Errors_say_what_to_do(int code, string expected) =>
        Assert.Contains(expected, OptionalFeatures.DescribeError(code));

    // ─── Real Windows ───────────────────────────────────────────────────────

    [SystemFact]
    public void Telnet_client_is_turned_on_and_off_again()
    {
        static bool IsOn() => OptionalFeatures.List().Single(f => f.Feature.Id == "TelnetClient").IsOn;
        var before = IsOn();

        OptionalFeatures.Set(Feature("TelnetClient"), !before, _ => { });
        Assert.Equal(!before, IsOn());

        OptionalFeatures.Set(Feature("TelnetClient"), before, _ => { });
        Assert.Equal(before, IsOn());
    }

    [SystemFact]
    public void An_unknown_feature_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() =>
            OptionalFeatures.Set(new OptionalFeature("KasparNoSuchFeature", "", ""), on: true, _ => { }));
}
