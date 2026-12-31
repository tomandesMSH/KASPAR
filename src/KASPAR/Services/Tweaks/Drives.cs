using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KASPAR.Services.Tweaks;

/// <summary>A drive in or on this PC. The numbers are the ones of Windows; null if the drive does not tell.</summary>
/// <param name="Letters">Those of its partitions, for example "CD"; null if there are none.</param>
/// <param name="Wear">How much of the lifetime an SSD is made for is used up, in percent.</param>
internal sealed record PhysicalDrive(
    string? Name, string? Letters, long? Size, int? MediaType, int? BusType, int? Health, int? Temperature, int? Wear, int? Hours)
{
    /// <summary>For example "NVMe SSD, 954 GB, used for C: D:".</summary>
    public string Details => string.Join(", ", new[]
    {
        (BusType, MediaType) switch
        {
            (17, _) => "NVMe SSD",
            (7, 4) => "USB SSD",
            (7, _) => "USB drive",
            (_, 4) => "SSD",
            (_, 3) => "Hard disk",
            _ => null,
        },
        Size > 0 ? DiskCleanup.FormatSize(Size.Value) : null,
        string.IsNullOrEmpty(Letters) ? null : $"used for {string.Join(' ', Letters.Order().Select(l => $"{l}:"))}",
    }.OfType<string>());

    /// <summary>Windows expects it to fail, or it has done what it was made for.</summary>
    public bool NeedsAttention => Health is 1 or 2 || Wear >= 90;

    public string Condition
    {
        get
        {
            var state = Health switch
            {
                0 => Wear >= 90 ? "Nearly worn out. Back up your files and plan a new drive" : "Healthy",
                1 => "Windows warns about this drive. Back up your files now",
                2 => "This drive is failing. Back up your files now",
                _ => "Does not tell its condition",
            };
            // Many drives answer 0 for what they do not measure.
            var numbers = new[]
            {
                Temperature > 0 ? $"{Temperature} °C" : null,
                Wear > 0 ? $"{Wear}% of its expected life used" : null,
                Hours > 0 ? $"on for {Hours.Value.ToString("N0", CultureInfo.InvariantCulture)} hours" : null,
            }.OfType<string>().ToList();
            return numbers.Count == 0 ? state : $"{state}. {string.Join(", ", numbers)}";
        }
    }
}

/// <param name="Id">The recovery screen shows it too, so the right key can be found.</param>
/// <param name="Key">48 digits. Opens the drive on any PC.</param>
internal sealed record RecoveryKey(string? Id, string? Key);

/// <summary>What BitLocker, also called device encryption, does with a volume. The numbers are the ones of Windows.</summary>
internal sealed record EncryptedVolume(
    string? Letter, int? Protection, int? Conversion, int? Percent, int? Lock, IReadOnlyList<RecoveryKey>? Keys)
{
    public string Name => string.IsNullOrEmpty(Letter) ? "Drive without a letter" : $"Drive {Letter}";

    public bool IsLocked => Lock == 1;

    /// <summary>Without the key, a new mainboard or a forgotten password can mean that all files are lost.</summary>
    public bool NeedsKey => IsLocked || Protection == 1;

    public IReadOnlyList<RecoveryKey> UsableKeys => (Keys ?? []).Where(k => !string.IsNullOrEmpty(k.Key)).ToList();

    public string State => this switch
    {
        { IsLocked: true } => "Locked. Unlock it in File Explorer to see its recovery key",
        { Conversion: 0 } => "Not encrypted",
        { Conversion: 2 or 4 } => $"Being encrypted, {Percent ?? 0}% done",
        { Conversion: 3 or 5 } => $"Being decrypted, {Percent ?? 0}% still encrypted",
        { Protection: 1, UsableKeys.Count: 0 } => "Encrypted, but without a recovery key. Add one in the BitLocker settings of Windows",
        { Protection: 1 } => "Encrypted",
        { Conversion: 1, Protection: 0 } => "Encrypted, but the protection is off, so it opens without a key",
        _ => "Windows does not tell whether it is encrypted",
    };
}

/// <param name="Volumes">Null if this Windows has no BitLocker or does not answer.</param>
internal sealed record DriveReport(IReadOnlyList<PhysicalDrive>? Disks, IReadOnlyList<EncryptedVolume>? Volumes);

/// <summary>Reads the condition of the drives and their BitLocker recovery keys. Changes nothing.</summary>
internal static class Drives
{
    private const string PowerShell = @"WindowsPowerShell\v1.0\powershell.exe";

    /// <summary>
    /// The classes behind Get-PhysicalDisk and Get-BitLockerVolume. Those commands translate the values or are missing in
    /// Windows Home. No double quotes in here, because all of it is one argument in double quotes.
    /// </summary>
    private const string Script =
        "$ErrorActionPreference = 'Stop'; [Console]::OutputEncoding = New-Object Text.UTF8Encoding $false; "
        // Named with their folder, because KASPAR started from PowerShell 7 would look for modules in other places first.
        + @"Import-Module $PSHOME\Modules\Microsoft.PowerShell.Utility, $PSHOME\Modules\CimCmdlets; "
        + "$storage = 'root/Microsoft/Windows/Storage'; $letters = @{}; "
        + "Get-CimInstance -Namespace $storage -ClassName MSFT_Partition | Where-Object { [int]$_.DriveLetter } | "
        + "ForEach-Object { $letters[[string]$_.DiskNumber] += [string]$_.DriveLetter }; "
        + "$disks = @(Get-CimInstance -Namespace $storage -ClassName MSFT_PhysicalDisk | Sort-Object { [int]$_.DeviceId } | ForEach-Object { "
        + "$disk = $_; $more = $null; "
        // Not every drive has these counters.
        + "try { $more = Get-CimAssociatedInstance -InputObject $disk -ResultClassName MSFT_StorageReliabilityCounter | Select-Object -First 1 } catch { }; "
        + "[pscustomobject]@{ Name = $disk.FriendlyName; Letters = $letters[[string]$disk.DeviceId]; Size = $disk.Size; "
        + "MediaType = $disk.MediaType; BusType = $disk.BusType; Health = $disk.HealthStatus; "
        + "Temperature = $more.Temperature; Wear = $more.Wear; Hours = $more.PowerOnHours } }); "
        + "$volumes = $null; try { "
        + "$found = @(Get-CimInstance -Namespace root/cimv2/Security/MicrosoftVolumeEncryption -ClassName Win32_EncryptableVolume | Sort-Object DriveLetter); "
        + "$volumes = @($found | ForEach-Object { $volume = $_; "
        + "$status = Invoke-CimMethod -InputObject $volume -MethodName GetConversionStatus -Arguments @{ PrecisionFactor = [uint32]0 }; "
        + "$lock = Invoke-CimMethod -InputObject $volume -MethodName GetLockStatus; "
        // 3 is the recovery key with 48 digits.
        + "$ids = (Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectors -Arguments @{ KeyProtectorType = [uint32]3 }).VolumeKeyProtectorID; "
        + "$keys = @(foreach ($id in $ids) { [pscustomobject]@{ Id = $id; Key = "
        + "(Invoke-CimMethod -InputObject $volume -MethodName GetKeyProtectorNumericalPassword -Arguments @{ VolumeKeyProtectorID = $id }).NumericalPassword } }); "
        + "[pscustomobject]@{ Letter = $volume.DriveLetter; Protection = $volume.ProtectionStatus; "
        + "Conversion = $(if ($status.ReturnValue -eq 0) { $status.ConversionStatus }); Percent = $status.EncryptionPercentage; "
        + "Lock = $lock.LockStatus; Keys = $keys } }) } catch { }; "
        + "[pscustomobject]@{ Disks = $disks; Volumes = $volumes } | ConvertTo-Json -Depth 6 -Compress";

    /// <summary>Takes a few seconds.</summary>
    public static DriveReport Read()
    {
        var (code, output) = SystemCommand.Read(PowerShell,
            $"-NoProfile -NonInteractive -Command \"{Script}\"", TimeSpan.FromMinutes(2), Encoding.UTF8);
        return code == 0
            ? Parse(output)
            : throw new InvalidOperationException($"Windows did not say anything about the drives (code {code}).");
    }

    internal static DriveReport Parse(string json)
    {
        DriveReport? report;
        try
        {
            report = JsonSerializer.Deserialize(json, DriveJson.Default.DriveReport);
        }
        catch (JsonException)
        {
            // Without the original error, because it can contain a part of the text and so of a key.
            report = null;
        }
        if (report is null)
        {
            throw new InvalidOperationException("Windows gave an answer about the drives that KASPAR does not understand.");
        }
        // Small partitions of Windows itself, which are never encrypted.
        return report with { Volumes = report.Volumes?.Where(v => !string.IsNullOrEmpty(v.Letter) || v.NeedsKey).ToList() };
    }

    /// <summary>All recovery keys as text to print or keep; null if there are none.</summary>
    internal static string? KeysToText(IEnumerable<EncryptedVolume> volumes, DateTime now)
    {
        var withKeys = volumes.Where(v => v.UsableKeys.Count > 0).ToList();
        if (withKeys.Count == 0)
        {
            return null;
        }
        var text = new StringBuilder()
            .AppendLine($"BitLocker recovery keys, {now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}")
            .AppendLine("If Windows asks for one, compare the Key ID on the screen with the ones here.")
            .AppendLine("Anyone with a key can open the drive, so keep this in a safe place, not on the drive itself.");
        foreach (var volume in withKeys)
        {
            text.AppendLine().AppendLine(volume.Name);
            foreach (var key in volume.UsableKeys)
            {
                text.AppendLine(Describe(key));
            }
        }
        return text.ToString();
    }

    internal static string Describe(RecoveryKey key) =>
        $"Key ID: {key.Id?.Trim('{', '}')}{Environment.NewLine}Recovery key: {key.Key}";
}

[JsonSerializable(typeof(DriveReport))]
internal sealed partial class DriveJson : JsonSerializerContext;
