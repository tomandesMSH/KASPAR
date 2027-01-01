using KASPAR.Services.Tweaks;
using Xunit;

namespace KASPAR.Tests;

public sealed class DrivesTests : IDisposable
{
    private const string Key = "111111-222222-333333-444444-555555-666666-777777-888888";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static readonly EncryptedVolume Encrypted = new("C:", 1, 1, 100, 0, [new("{ABCD}", Key)]);
    private static readonly EncryptedVolume Plain = new("D:", 0, 0, 0, 0, []);
    private static readonly EncryptedVolume Locked = new("E:", 2, null, null, 1, []);

    /// <summary>Written the way ConvertTo-Json of Windows PowerShell does it.</summary>
    [Fact]
    public void The_answer_of_Windows_is_read()
    {
        var report = Drives.Parse("""
            {"Disks":[
              {"Name":"Samsung SSD 990","Letters":"DC","Size":1000204886016,"MediaType":4,"BusType":17,"Health":0,"Temperature":38,"Wear":3,"Hours":4210},
              {"Name":"Old disk","Letters":null,"Size":500107862016,"MediaType":3,"BusType":11,"Health":1,"Temperature":null,"Wear":null,"Hours":null}],
             "Volumes":[
              {"Letter":"C:","Protection":1,"Conversion":1,"Percent":100,"Lock":0,"Keys":[{"Id":"{ABCD}","Key":"111111-222222"}]},
              {"Letter":null,"Protection":0,"Conversion":0,"Percent":0,"Lock":0,"Keys":[]}]}
            """);

        Assert.Equal("NVMe SSD, 932 GB, used for C: D:", report.Disks![0].Details);
        Assert.Equal("Healthy. 38 °C, 3% of its expected life used, on for 4,210 hours", report.Disks[0].Condition);
        Assert.False(report.Disks[0].NeedsAttention);
        Assert.Equal("Hard disk, 466 GB", report.Disks[1].Details);
        Assert.Equal("Windows warns about this drive. Back up your files now", report.Disks[1].Condition);
        Assert.True(report.Disks[1].NeedsAttention);

        // The one without a letter is a small partition of Windows.
        var volume = Assert.Single(report.Volumes!);
        Assert.Equal("111111-222222", Assert.Single(volume.UsableKeys).Key);
    }

    [Fact]
    public void A_Windows_without_BitLocker_still_shows_its_drives()
    {
        var report = Drives.Parse("""{"Disks":[],"Volumes":null}""");
        Assert.Empty(report.Disks!);
        Assert.Null(report.Volumes);
    }

    [Fact]
    public void An_error_never_contains_a_key()
    {
        var error = Assert.Throws<InvalidOperationException>(() => Drives.Parse($"{{\"Volumes\":[{{\"Keys\":\"{Key}\"}}]}}"));
        Assert.DoesNotContain("111111", error.ToString());
        Assert.Throws<InvalidOperationException>(() => Drives.Parse(""));
    }

    [Theory]
    [InlineData(0, 0, false, "Healthy")]
    [InlineData(0, 95, true, "Nearly worn out")]
    [InlineData(2, 0, true, "This drive is failing")]
    [InlineData(5, 0, false, "Does not tell")]
    public void Bad_drives_stand_out(int health, int wear, bool needsAttention, string condition)
    {
        var drive = new PhysicalDrive("Disk", null, null, 0, 0, health, 0, wear, 0);
        Assert.Equal(needsAttention, drive.NeedsAttention);
        Assert.StartsWith(condition, drive.Condition);
        Assert.Equal("", drive.Details);
    }

    [Fact]
    public void The_state_of_a_volume_is_told_in_words()
    {
        Assert.Equal("Encrypted", Encrypted.State);
        Assert.Contains("without a recovery key", (Encrypted with { Keys = [] }).State);
        // How a new PC waits for a Microsoft account.
        Assert.Contains("protection is off", (Encrypted with { Protection = 0, Keys = null }).State);
        Assert.Equal("Being encrypted, 40% done", (Encrypted with { Conversion = 2, Percent = 40 }).State);
        Assert.Equal("Not encrypted", Plain.State);
        Assert.StartsWith("Locked", Locked.State);
        Assert.Contains("does not tell", (Plain with { Conversion = null }).State);
    }

    [Fact]
    public void Recovery_keys_are_saved_with_the_id_the_recovery_screen_shows()
    {
        Assert.Equal("1 recovery key(s) saved", PcBackup.SaveRecoveryKeys(_dir, [Encrypted, Plain]).Message);

        var text = File.ReadAllText(Path.Combine(_dir, "BitLocker recovery keys.txt"));
        Assert.Contains("Drive C:", text);
        Assert.Contains("Key ID: ABCD", text);
        Assert.Contains($"Recovery key: {Key}", text);
        Assert.DoesNotContain("Drive D:", text);
    }

    [Fact]
    public void Without_encryption_no_file_is_written()
    {
        Assert.Equal("no drive needs a recovery key", PcBackup.SaveRecoveryKeys(_dir, [Plain]).Message);
        Assert.Throws<InvalidOperationException>(() => PcBackup.SaveRecoveryKeys(_dir, null));
        Assert.False(Directory.Exists(_dir));
    }

    /// <summary>The file would look complete, and the missing drive be noticed only when it is too late.</summary>
    [Fact]
    public void A_drive_whose_key_is_missing_is_an_error_but_the_others_are_saved()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => PcBackup.SaveRecoveryKeys(_dir, [Encrypted, Locked, Encrypted with { Letter = "F:", Keys = [] }]));
        Assert.Equal("Drive E: is locked, Drive F: has no recovery key; 1 recovery key(s) were saved", error.Message);
        Assert.True(File.Exists(Path.Combine(_dir, "BitLocker recovery keys.txt")));
    }
}
