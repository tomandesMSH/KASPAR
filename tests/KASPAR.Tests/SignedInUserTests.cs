using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

/// <summary>KASPAR started with the password of another account has to change the settings of the user who is signed in.</summary>
public sealed class SignedInUserTests : IDisposable
{
    private const string Anna = "S-1-5-21-1-2-3-1001", Ben = "S-1-5-21-1-2-3-1002";
    private const string Id = @"CurrentUser\K\V", PcId = @"LocalMachine\K\V", RegionId = @"DeviceSetupRegion\Earlier";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private string StorePath => Path.Combine(_dir, "original.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private OriginalValueStore StoreOf(string? user) => new(StorePath, () => user);

    private static Dictionary<string, SavedValue?> Values(int number) => new()
    {
        [Id] = new(number, null),
        [RegionId] = new(null, number.ToString()),
    };

    [Fact]
    public void Earlier_settings_of_each_user_are_kept_apart()
    {
        StoreOf(null).Save(Values(1));
        StoreOf(Anna).Save(Values(2));

        Assert.Equal(1, StoreOf(null).Find(Id)?.Number);
        Assert.Equal(2, StoreOf(Anna).Find(Id)?.Number);
        Assert.Equal("2", StoreOf(Anna).Find(RegionId)?.Text);
        Assert.Null(StoreOf(Ben).Find(Id));

        StoreOf(Anna).Remove([Id, RegionId]);
        Assert.Null(StoreOf(Anna).Find(Id));
        Assert.Equal(1, StoreOf(null).Find(Id)?.Number);

        StoreOf(null).Save(new Dictionary<string, SavedValue?> { [Id] = null });
        Assert.Null(StoreOf(null).Find(Id));
    }

    [Fact]
    public void Earlier_settings_of_the_PC_are_the_same_for_everybody()
    {
        StoreOf(Anna).Save(new Dictionary<string, SavedValue?> { [PcId] = new(3, null) });

        Assert.Equal(3, StoreOf(null).Find(PcId)?.Number);
        Assert.Equal([PcId], StoreOf(Ben).Ids("LocalMachine"));
    }

    [Fact]
    public void Lists_only_the_settings_of_the_signed_in_user()
    {
        StoreOf(Anna).Save(Values(1));
        StoreOf(null).Save(new Dictionary<string, SavedValue?> { [@"CurrentUser\Other"] = new(2, null) });

        Assert.Equal([Id], StoreOf(Anna).Ids(@"CurrentUser\"));
        Assert.Empty(StoreOf(Ben).Ids(@"CurrentUser\"));
        Assert.Equal([@"CurrentUser\Other"], StoreOf(null).Ids(@"CurrentUser\"));
    }

    [Fact]
    public void Settings_saved_by_an_earlier_version_are_still_found()
    {
        new OriginalValueStore(StorePath).Save(Values(4));
        Assert.Equal(4, StoreOf(null).Find(Id)?.Number);
    }

    [Fact]
    public void Each_user_has_a_list_of_applied_tweaks()
    {
        Assert.Equal("applied-tweaks.json", AppliedTweakStore.FileName(null));
        Assert.NotEqual(AppliedTweakStore.FileName(Anna), AppliedTweakStore.FileName(Ben));
    }

    [Theory]
    [InlineData(@"""%LocalAppData%\App\app.exe"" /x", @"""C:\Users\Anna\AppData\Local\App\app.exe"" /x")]
    [InlineData(@"%APPDATA%\app.exe", @"%APPDATA%\app.exe")] // not known, and the one of this process is somebody else's
    [InlineData(@"%KASPAR_NO_SUCH_VARIABLE%\app.exe", @"%KASPAR_NO_SUCH_VARIABLE%\app.exe")]
    [InlineData("100% sure", "100% sure")]
    public void Personal_variables_are_those_of_the_user(string text, string expected) =>
        Assert.Equal(expected, SignedInUser.Expand(text, name =>
            name.Equals("LOCALAPPDATA", StringComparison.OrdinalIgnoreCase) ? @"C:\Users\Anna\AppData\Local" : null));

    [Fact]
    public void Other_variables_are_those_of_the_PC()
    {
        var name = "KASPAR_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, @"C:\Windows");
        try
        {
            Assert.Equal(@"C:\Windows\a.exe", SignedInUser.Expand($@"%{name}%\a.exe", _ => throw new InvalidOperationException()));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }
}
