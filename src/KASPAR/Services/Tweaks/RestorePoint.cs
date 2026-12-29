using System.Diagnostics;
using System.Text;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>Creates a System Restore point (replaces RestorePoint_Apply.exe + restorepointhelper.ps1).</summary>
internal static class RestorePoint
{
    private const string Script = """
        # Progress records would end up in the redirected stderr as CLIXML.
        $ProgressPreference = 'SilentlyContinue'
        try {
            Checkpoint-Computer -Description 'KASPAR Restore Point' -RestorePointType MODIFY_SETTINGS -ErrorAction Stop
        } catch {
            [Console]::Error.WriteLine("Failed to create restore point: $_")
            exit 1
        }
        """;

    private const string SettingsPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyName = "SystemRestorePointCreationFrequency";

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
            RunScript();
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

    private static void RunScript()
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("powershell.exe")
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

        if (!process.WaitForExit(60_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw new TimeoutException("Restore point creation timed out.");
        }

        if (process.ExitCode != 0)
        {
            var message = stderr.GetAwaiter().GetResult().Trim();
            throw new InvalidOperationException(message.Length == 0 ? $"PowerShell exited with code {process.ExitCode}" : message);
        }
    }
}
