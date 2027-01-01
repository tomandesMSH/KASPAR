namespace KASPAR.Services.Tweaks;

/// <summary>One thing the Fix Problems tool can do.</summary>
/// <param name="Run">Throws if it did not work. Gets a callback for its progress in percent.</param>
internal sealed record Repair(string Name, string Description, Action<Action<int>> Run, bool NeedsRestart = false);

/// <summary>Well-known repairs that need no choices. They only use tools and folders that belong to Windows.</summary>
internal static class Repairs
{
    private static readonly TimeSpan Short = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Long = TimeSpan.FromHours(2);

    public static IReadOnlyList<Repair> All { get; } =
    [
        new("Taskbar, Start or desktop hangs", "Restarts Explorer. Open folder windows are closed",
            _ => TweakLibrary.RestartExplorer()),
        new("Printer does not print", "Deletes all waiting print jobs and restarts the print service",
            _ => ClearPrintQueue()),
        new("Websites do not open", "Clears saved DNS answers and resets Winsock. A VPN program may have to be installed again",
            _ => ResetNetwork(), NeedsRestart: true),
        new("Windows Update fails", "Deletes its downloads and its list of past updates. Installed updates stay",
            _ => ResetWindowsUpdate()),
        new("Clock is wrong", "Gets the time from the internet again",
            _ => SyncClock()),
        new("Windows files are damaged", "Checks and repairs them with DISM and SFC. Takes 10 to 60 minutes and needs the internet",
            RepairSystemFiles),
    ];

    private static void ClearPrintQueue()
    {
        Stop("Spooler");
        int left;
        try
        {
            left = DeleteFiles(Path.Combine(Environment.SystemDirectory, "spool", "PRINTERS"));
        }
        finally
        {
            // Also if it was stopped before, because then nothing can be printed.
            Start("Spooler");
        }
        if (left > 0)
        {
            throw new IOException($"{left} file(s) of the print queue could not be deleted.");
        }
    }

    private static void ResetNetwork()
    {
        Check("ipconfig.exe", "/flushdns");
        Check("netsh.exe", "winsock reset");
    }

    /// <summary>Microsoft's own steps: stop the service and delete its folder, which Windows then creates again.</summary>
    private static void ResetWindowsUpdate()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution");
        var transfersRan = Stop("bits");
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                // Every time, because Windows may start it again at any moment. It also comes back by itself afterwards.
                Stop("wuauserv");
                try
                {
                    MoveAwayAndDelete(folder);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 5)
                    {
                        throw new IOException("Windows Update is busy. Restart the PC and try again.", ex);
                    }
                    Thread.Sleep(1000);
                }
            }
        }
        finally
        {
            if (transfersRan)
            {
                Start("bits");
            }
        }
    }

    private static void SyncClock()
    {
        // Off by default on many PCs. The exit code says nothing, it is also an error if the service runs already.
        SystemCommand.Run("net.exe", "start w32time", Short);
        Check("w32tm.exe", "/resync /rediscover");
    }

    private static void RepairSystemFiles(Action<int> percent)
    {
        const int restartRequired = 3010;
        // DISM first, because SFC takes its replacements from the files DISM repairs.
        var dism = SystemCommand.Run("dism.exe", "/Online /Cleanup-Image /RestoreHealth /NoRestart", Long, p => percent(p / 2));
        // Even if DISM failed, for example without internet: SFC may still have what it needs.
        var sfc = SystemCommand.Run("sfc.exe", "/scannow", Long, p => percent(50 + p / 2));

        var problems = new List<string>();
        if (dism is not (0 or restartRequired))
        {
            problems.Add($"DISM reported error 0x{dism:X8}, see Logs\\DISM\\dism.log in the Windows folder.");
        }
        if (sfc != 0)
        {
            problems.Add($"SFC reported error {sfc}, see Logs\\CBS\\CBS.log in the Windows folder.");
        }
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", problems));
        }
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    /// <summary>Returns whether the service was running. One that is stopped already is fine.</summary>
    private static bool Stop(string service) => SystemCommand.Run("net.exe", $"stop {service} /y", Short) == 0;

    private static void Start(string service)
    {
        if (SystemCommand.Run("net.exe", $"start {service}", Short) != 0)
        {
            throw new InvalidOperationException(WindowsServices.IsDisabled(service)
                ? $"The service {service} is turned off. If KASPAR did that, turn it on in Background Services."
                : $"The service {service} could not be started.");
        }
    }

    private static void Check(string tool, string arguments)
    {
        if (SystemCommand.Run(tool, arguments, Short) is var code && code != 0)
        {
            throw new InvalidOperationException($"{tool} {arguments} failed (error {code}).");
        }
    }

    /// <summary>Deletes the files directly in a folder and returns how many are still there.</summary>
    internal static int DeleteFiles(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return 0;
        }
        var left = 0;
        foreach (var file in Directory.GetFiles(folder))
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left++;
            }
        }
        return left;
    }

    /// <summary>
    /// Renames the folder before deleting it, so it is either gone as a whole or, if a file in it is in use, untouched.
    /// </summary>
    internal static void MoveAwayAndDelete(string folder)
    {
        var old = folder + ".kaspar-old";
        if (Directory.Exists(old))
        {
            Directory.Delete(old, recursive: true); // left over from last time
        }
        if (!Directory.Exists(folder))
        {
            return;
        }
        Directory.Move(folder, old);
        try
        {
            Directory.Delete(old, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Windows no longer uses it; the next run deletes the rest.
        }
    }
}
