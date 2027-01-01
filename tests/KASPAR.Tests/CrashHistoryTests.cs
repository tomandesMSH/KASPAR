using KASPAR.Services.Tweaks;
using Xunit;
using LogEvent = KASPAR.Services.Tweaks.CrashHistory.LogEvent;

namespace KASPAR.Tests;

public class CrashHistoryTests
{
    private static readonly DateTime Noon = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    private static LogEvent Start(DateTime time, long code = 0, params (string?, string)[] more) =>
        new("Microsoft-Windows-Kernel-Power", 41, time, [("BugcheckCode", $"{code}"), .. more]);

    private static LogEvent BlueScreen(DateTime time, string code) =>
        new("Microsoft-Windows-WER-SystemErrorReporting", 1001, time, [("param1", $"{code} (0x0000000000000003, 0x0)")]);

    private static LogEvent Program(string provider, params string[] data) =>
        new(provider, 1000, Noon, data.Select(d => ((string?)null, d)).ToList());

    private static IReadOnlyList<CrashEntry> Windows(params LogEvent[] events) => CrashHistory.Report(events, [], []).Windows;

    /// <summary>Written the way wevtutil does it, with a character that XML does not allow.</summary>
    [Fact]
    public void The_answer_of_Windows_is_read()
    {
        var events = CrashHistory.Parse("\uFEFF" + """
            <Events><Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-WER-SystemErrorReporting' Guid='{abce23e7-de45-4366-8631-84fa6c525952}' EventSourceName='BugCheck'/><EventID Qualifiers='16384'>1001</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-30T12:00:00.1234567Z'/><Channel>System</Channel></System><EventData><Data Name='param1'>0x0000009f (0x0000000000000003, 0xffffe001)</Data><Data Name='param2'>C:\WINDOWS\MEMORY.DMP</Data></EventData></Event>
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Application Hang'/><EventID Qualifiers='0'>1002</EventID><TimeCreated SystemTime='2026-12-30T12:00:00Z'/></System><EventData><Data>Příklad.exe&#x1;</Data><Data></Data><Binary>00</Binary></EventData></Event>
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='No time'/><EventID>1</EventID></System></Event></Events>
            """);

        Assert.Equal(2, events.Count);
        Assert.Equal(1001, events[0].Id);
        Assert.Equal(DateTimeKind.Utc, events[0].Time.Kind);
        Assert.Equal(12, events[0].Time.Hour);
        Assert.Equal(@"C:\WINDOWS\MEMORY.DMP", events[0]["param2"]);
        Assert.StartsWith("Příklad.exe", events[1][0]);
        Assert.Null(events[1][1]);
        Assert.Null(events[1][9]);
    }

    [Fact]
    public void An_empty_log_is_no_error_but_a_broken_answer_is()
    {
        Assert.Empty(CrashHistory.Parse("<Events></Events>"));
        Assert.True(CrashHistory.Report([], [], []).IsEmpty);
        Assert.Throws<InvalidOperationException>(() => CrashHistory.Parse(""));
        Assert.Throws<InvalidOperationException>(() => CrashHistory.Parse("<Events><Event>"));
    }

    [Theory]
    [InlineData(0x9F)]
    [InlineData(0)] // Windows does not always know the code yet when it starts.
    public void A_blue_screen_that_is_in_the_log_twice_counts_once(long codeAtStart)
    {
        var crash = Assert.Single(Windows(BlueScreen(Noon.AddSeconds(40), "0x0000009f"), Start(Noon, codeAtStart)));

        Assert.Equal("Blue screen DRIVER_POWER_STATE_FAILURE (0x9F)", crash.Title);
        Assert.Equal("once", crash.Happened);
        Assert.Equal(Noon.AddSeconds(40).ToLocalTime(), crash.Last);
        Assert.Contains("driver", crash.Advice);
    }

    [Fact]
    public void Crashes_soon_after_each_other_are_all_counted()
    {
        // The second one left no report, so only the start tells about it.
        var crash = Assert.Single(Windows(
            Start(Noon, 0x9F), BlueScreen(Noon.AddMinutes(1), "0x0000009f"), Start(Noon.AddMinutes(5), 0x9F)));
        Assert.Equal("2 times", crash.Happened);

        var other = Windows(BlueScreen(Noon, "0x0000009f"), Start(Noon.AddMinutes(1), 0x1A));
        Assert.Equal(2, other.Count);
        Assert.StartsWith("Blue screen MEMORY_MANAGEMENT", other[0].Title);
    }

    [Fact]
    public void Lost_power_and_a_held_power_button_are_told_apart()
    {
        var crashes = Windows(
            Start(Noon, 0, ("PowerButtonTimestamp", "0"), ("LongPowerButtonPressDetected", "false")),
            Start(Noon.AddHours(1), 0, ("PowerButtonTimestamp", "133801234567890123")),
            Start(Noon.AddHours(2), 0, ("LongPowerButtonPressDetected", "true")),
            Start(Noon.AddHours(3), 0x1C8));

        Assert.Equal(["Turned off with the power button", "Went off or froze without a blue screen"], crashes.Select(c => c.Title));
        Assert.Equal(["3 times", "once"], crashes.Select(c => c.Happened));
    }

    [Theory]
    [InlineData("0x00000abc", "Blue screen 0xABC")]
    [InlineData("0xc000021a", "Blue screen WINLOGON_FATAL_ERROR (0xC000021A)")]
    [InlineData("nothing", "Blue screen")]
    public void Unusual_codes_still_show(string code, string title) =>
        Assert.Equal(title, Assert.Single(Windows(BlueScreen(Noon, code))).Title);

    [Fact]
    public void Hardware_errors_name_the_part()
    {
        var titles = CrashHistory.Report([],
        [
            new("disk", 7, Noon.AddMinutes(4), [(null, @"\Device\Harddisk1\DR1")]),
            new("disk", 7, Noon.AddMinutes(3), [(null, @"\Device\Harddisk1\DR1")]),
            new("Microsoft-Windows-Ntfs", 55, Noon.AddMinutes(2), [("DriveName", "D:")]),
            new("Display", 4101, Noon.AddMinutes(1), [(null, "nvlddmkm"), (null, "")]),
            new("Microsoft-Windows-WHEA-Logger", 18, Noon, [("ErrorSource", "3")]),
        ], []).Hardware.Select(h => $"{h.Title}: {h.Happened}");

        Assert.Equal(
        [
            "Drive 1 has a bad block: 2 times", "The file system of D: is damaged: once",
            "The graphics driver nvlddmkm stopped for a moment: once", "The hardware reported an error: once",
        ], titles);
    }

    [Fact]
    public void Programs_are_counted_by_name_with_the_file_they_crash_in()
    {
        var report = CrashHistory.Report([], [],
        [
            Program("Application Hang", "editor.exe", "1.0"),
            Program("Application Error", "Game.exe", "1.0", "0", "overlay.dll", "1", "0", "c0000005"),
            Program("Application Error", "game.exe", "1.0", "0", "overlay.dll", "1", "0", "c0000005"),
            Program("Application Error", "game.exe", "1.0", "0", "game.exe", "1", "0", "c0000005"),
            Program("Application Hang", "game.exe", "1.0"),
        ]);

        Assert.Equal(["Game.exe", "editor.exe"], report.Programs.Select(p => p.Title));
        Assert.Equal("Crashed 3 times and stopped responding once", report.Programs[0].Happened);
        Assert.Equal("2 times in the file overlay.dll", report.Programs[0].Advice);
        Assert.Equal("Stopped responding once", report.Programs[1].Happened);
        Assert.Null(report.Programs[1].Advice);
        Assert.False(report.IsCut);
    }

    [Fact]
    public void The_report_has_no_folders_and_says_when_it_is_not_complete()
    {
        var crash = Program("Application Error", "game.exe", "1.0", "0", "overlay.dll", "1", "0", "c0000005", "0", "1", "0",
            @"C:\Users\Somebody\game.exe", @"C:\Users\Somebody\overlay.dll");
        var text = CrashHistory.ToText(CrashHistory.Report([], [], Enumerable.Repeat(crash, CrashHistory.MaxEvents).ToList()), Noon);

        Assert.Contains("Crashes of the last 30 days, 2026-12-30", text);
        Assert.Contains("- nothing recorded", text);
        Assert.Contains("- game.exe: Crashed 1000 times, last on 2026-12-30", text);
        Assert.Contains("In the file overlay.dll", text);
        Assert.DoesNotContain("Somebody", text);
        Assert.Contains("Older ones are not counted", text);
    }
}
