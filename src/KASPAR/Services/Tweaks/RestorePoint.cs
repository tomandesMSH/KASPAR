using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>Why Windows would refuse to create a restore point.</summary>
internal enum RestorePointObstacle
{
    None,
    /// <summary>System Protection is off, as on many new PCs. <see cref="RestorePoint.TurnOn"/> helps.</summary>
    TurnedOff,
    /// <summary>Turned off by a policy, so only whoever set it can turn it on.</summary>
    BlockedByPolicy,
}

/// <summary>Creates a System Restore point (replaces RestorePoint_Apply.exe + restorepointhelper.ps1).</summary>
internal static class RestorePoint
{
    private const string SettingsPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string PolicyPath = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";
    private const string ProductPath = @"SYSTEM\CurrentControlSet\Control\ProductOptions";
    private const string FrequencyName = "SystemRestorePointCreationFrequency";

    /// <summary>Only reports what is certain; anything else shows when Windows is asked to create the restore point.</summary>
    public static RestorePointObstacle Obstacle(IRegistryReader registry)
    {
        try
        {
            // Windows Server has no System Restore, so there is nothing to turn on.
            if (registry.ReadValue(RegistryHive.LocalMachine, ProductPath, "ProductType") is not "WinNT")
            {
                return RestorePointObstacle.None;
            }
            return registry.ReadValue(RegistryHive.LocalMachine, PolicyPath, "DisableSR") is 1 ? RestorePointObstacle.BlockedByPolicy
                : registry.ReadValue(RegistryHive.LocalMachine, SettingsPath, "RPSessionInterval") is 0 ? RestorePointObstacle.TurnedOff
                : RestorePointObstacle.None;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return RestorePointObstacle.None;
        }
    }

    /// <summary>Turns System Protection on for the drive Windows is on.</summary>
    public static void TurnOn() => RunScript(
        "Enable-ComputerRestore -Drive \"$env:SystemDrive\\\" -ErrorAction Stop", "Failed to turn on System Protection");

    public static void Create()
    {
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = baseKey.CreateSubKey(SettingsPath, writable: true);

        // Windows normally allows one restore point per 24h; lift the limit just for this call.
        // Done here and not in the script, so it is also put back when the script is killed.
        var previous = key.GetValue(FrequencyName);
        key.SetValue(FrequencyName, 0, RegistryValueKind.DWord);
        try
        {
            RunScript("Checkpoint-Computer -Description 'KASPAR Restore Point' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop",
                "Failed to create restore point");
        }
        finally
        {
            if (previous is null)
            {
                key.DeleteValue(FrequencyName, throwOnMissingValue: false);
            }
            else
            {
                key.SetValue(FrequencyName, previous);
            }
        }
    }

    /// <summary>A slow hard drive can take several minutes. Giving up early would report a failure while Windows still works on it.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    private static void RunScript(string command, string failure)
    {
        var script = $$"""
            # Progress records would end up in the redirected stderr as CLIXML.
            $ProgressPreference = 'SilentlyContinue'
            try {
                {{command}}
            } catch {
                [Console]::Error.WriteLine("{{failure}}: $_")
                exit 1
            }
            """;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(SystemCommand.PathOf(@"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            },
        };
        process.StartInfo.ArgumentList.Add("-NoProfile");
        process.StartInfo.ArgumentList.Add("-NonInteractive");
        process.StartInfo.ArgumentList.Add("-EncodedCommand");
        process.StartInfo.ArgumentList.Add(encoded);

        process.Start();
        var stderr = process.StandardError.ReadToEndAsync();

        if (!process.WaitForExit(Timeout))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException($"{failure}: Windows did not finish in time.");
        }

        if (process.ExitCode != 0)
        {
            var message = stderr.GetAwaiter().GetResult().Trim();
            throw new InvalidOperationException(message.Length == 0 ? $"PowerShell exited with code {process.ExitCode}" : message);
        }
    }
}
