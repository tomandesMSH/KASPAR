using System.Buffers.Binary;
using KASPAR.Services.Tweaks;
using Xunit;
using LogEvent = KASPAR.Services.Tweaks.CrashHistory.LogEvent;

namespace KASPAR.Tests;

public class SleepWakeTests
{
    private static readonly DateTime Noon = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private const string English = """
        DISPLAY:
        [PROCESS] \Device\HarddiskVolume3\Program Files (x86)\Player\player.exe
        Video playing

        SYSTEM:
        [DRIVER] Realtek High Definition Audio (HDAUDIO\FUNC_01&VEN_10EC&DEV_0295\4&1dbd9d6e&0&0001)
        An audio stream is currently in use.
        [PROCESS] \Device\HarddiskVolume3\Program Files (x86)\Player\player.exe
        [SERVICE] \Device\HarddiskVolume3\Windows\System32\svchost.exe (wuauserv)
        Downloading: part 1
        of the update:

        AWAYMODE:
        None.

        EXECUTION:
        [PROCESS] \Device\HarddiskVolume3\Windows\notthis.exe

        PERFBOOST:
        None.

        ACTIVELOCKSCREEN:
        None.

        """;

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Lists_what_keeps_the_PC_awake(string newLine)
    {
        var blockers = SleepWake.ParseBlockers(English.ReplaceLineEndings(newLine));

        Assert.Equal(
        [
            new SleepBlocker("player.exe", true, "Video playing"),
            new SleepBlocker("Realtek High Definition Audio", false, "An audio stream is currently in use."),
            new SleepBlocker("svchost.exe (wuauserv)", false, "Downloading: part 1 of the update:"),
        ], blockers);
        Assert.StartsWith("Keeps the screen on", blockers[0].Effect);
        Assert.Equal("Keeps the PC awake", blockers[1].Effect);
    }

    [Fact]
    public void Does_not_depend_on_the_words()
    {
        var blocker = Assert.Single(SleepWake.ParseBlockers("""
            BILDSCHIRM:
            Keine.

            SYSTEM:
            [PROZESS] \Device\HarddiskVolume3\Spiel\spiel.exe

            ABWESENHEIT:
            Keine.
            """));
        Assert.Equal(new SleepBlocker("spiel.exe", false, null), blocker);
    }

    [Fact]
    public void Nothing_keeps_the_PC_awake() => Assert.Empty(SleepWake.ParseBlockers("DISPLAY:\r\nNone.\r\n\r\nSYSTEM:\r\nNone.\r\n"));

    private static LogEvent Wake(int hour, string text = "", string owner = "") =>
        new("Microsoft-Windows-Power-Troubleshooter", 1, Noon.AddHours(hour), [("WakeSourceText", text), ("WakeTimerOwner", owner)]);

    [Fact]
    public void Wakes_are_counted_by_what_caused_them()
    {
        const string task = "Windows will execute 'Backup' scheduled task that requested waking the computer.";
        var causes = SleepWake.Causes(
        [
            Wake(5, "HID-compliant mouse"), Wake(4, task, @"\Device\HarddiskVolume3\Windows\System32\svchost.exe"),
            Wake(3), Wake(2, "HID-compliant mouse"), Wake(1, "", @"\Device\HarddiskVolume3\Tool\tool.exe"),
        ]);

        Assert.Equal(
        [
            new WakeCause(WakeKind.Device, "HID-compliant mouse", 2, Noon.AddHours(5).ToLocalTime()),
            new WakeCause(WakeKind.Timer, task, 1, Noon.AddHours(4).ToLocalTime()),
            new WakeCause(WakeKind.Unknown, "Power button, lid or unknown", 1, Noon.AddHours(3).ToLocalTime()),
            new WakeCause(WakeKind.Timer, "A timer of tool.exe", 1, Noon.AddHours(1).ToLocalTime()),
        ], causes);
        Assert.StartsWith("Woke the PC 2 times, last on 2026-12-", causes[0].When);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(2, 0, true)]
    [InlineData(0, 1, true)]
    public void Timers_are_off_only_if_they_are_everywhere(uint pluggedIn, uint onBattery, bool isOn) =>
        Assert.Equal(isOn, new WakeTimers(pluggedIn, onBattery).IsOn);

    private static Battery? Parse(uint capabilities, uint designed, uint full, uint cycles)
    {
        var information = new byte[Batteries.InformationSize];
        foreach (var (offset, value) in new[] { (0, capabilities), (12, designed), (16, full), (20, 1u), (24, 2u), (28, 3u), (32, cycles) })
        {
            BinaryPrimitives.WriteUInt32LittleEndian(information.AsSpan(offset), value);
        }
        return Batteries.Parse(information);
    }

    [Theory]
    [InlineData(50000, 45000, 120, "Good: holds 90% of what it did when new. 45.0 of 50.0 Wh, 120 charge cycles")]
    [InlineData(50000, 51000, 0, "Good: holds 100% of what it did when new. 51.0 of 50.0 Wh")]
    [InlineData(50000, 30000, 0, "Worn: holds 60% of what it did when new. 30.0 of 50.0 Wh")]
    [InlineData(50000, 10000, 1500, "Worn out: holds 20% of what it did when new. A new battery would last much longer. 10.0 of 50.0 Wh, 1,500 charge cycles")]
    [InlineData(uint.MaxValue, 10000, 0, "Does not tell how worn it is")]
    [InlineData(0, 0, 7, "Does not tell how worn it is. 7 charge cycles")]
    public void A_battery_says_how_worn_it_is(uint designed, uint full, uint cycles, string condition) =>
        Assert.Equal(condition, Parse(0x80000000, designed, full, cycles)?.Condition);

    [Fact]
    public void Only_batteries_that_run_the_PC_count()
    {
        Assert.Null(Parse(0, 100, 90, 0)); // of a mouse
        Assert.Null(Parse(0xA0000000, 100, 90, 0)); // an emergency power supply
        // Without a unit there are no watt hours.
        Assert.Equal("Good: holds 90% of what it did when new", Parse(0xC0000000, 100, 90, 0)?.Condition);
    }
}
