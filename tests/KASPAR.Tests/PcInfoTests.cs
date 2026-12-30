using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class PcInfoTests
{
    private const string CurrentVersion = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    [Theory]
    [InlineData(26100, "Windows 11 Pro 24H2")]
    [InlineData(19045, "Windows 10 Pro 24H2")]
    public void Windows_11_is_not_called_windows_10(int build, string expected)
    {
        var registry = new FakeRegistry();
        registry.Values[(RegistryHive.LocalMachine, CurrentVersion, "ProductName")] = "Windows 10 Pro";
        registry.Values[(RegistryHive.LocalMachine, CurrentVersion, "DisplayVersion")] = "24H2";
        Assert.Equal(expected, PcInfo.WindowsName(registry, build));
    }

    [Fact]
    public void Missing_or_unreadable_values_are_left_out()
    {
        Assert.Null(PcInfo.WindowsName(new FakeRegistry(), 26100));
        Assert.Null(PcInfo.WindowsName(new FakeRegistry { Error = new UnauthorizedAccessException() }, 26100));
    }

    [Theory]
    [InlineData(0, 0, 1, "1 minute")]
    [InlineData(0, 1, 30, "1 hour 30 minutes")]
    [InlineData(3, 1, 59, "3 days 1 hour")]
    public void Uptime_is_in_words(int days, int hours, int minutes, string expected) =>
        Assert.Equal(expected, PcInfo.FormatUptime(new TimeSpan(days, hours, minutes, 0)));

    [Fact]
    public void Copied_text_lists_everything()
    {
        var text = PcInfo.ToText([("Memory", "16 GB")], ["Drive C: 5 GB free of 9 GB"], "1.2.3", ["Dark Mode", "Seconds in the Clock"]);
        Assert.Equal(
            ["KASPAR: 1.2.3", "Memory: 16 GB", "Drive C: 5 GB free of 9 GB", "Tweaks on: Dark Mode, Seconds in the Clock"],
            text.Split(Environment.NewLine));
        Assert.EndsWith("Tweaks on: none", PcInfo.ToText([], [], "1.2.3", []));
    }

    [SystemFact]
    public void Reads_this_pc()
    {
        var labels = PcInfo.Read(new SystemRegistry()).Select(r => r.Label).ToList();
        Assert.Contains("Windows", labels);
        Assert.Contains("Processor", labels);
        Assert.Contains("Memory", labels);
    }
}
