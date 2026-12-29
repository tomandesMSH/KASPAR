using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KASPAR.Services;

public static class AdminService
{
    public static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    /// <summary>
    /// The user signed in to this session if KASPAR runs as somebody else, otherwise null. That happens when a standard
    /// user enters another account's password in the UAC prompt; HKEY_CURRENT_USER is then that other account's.
    /// </summary>
    public static string? OtherSignedInUser()
    {
        if (!WTSQuerySessionInformation(0, WtsCurrentSession, WtsUserName, out var buffer, out _))
        {
            return null;
        }
        try
        {
            var signedIn = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrEmpty(signedIn) || signedIn.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase)
                ? null
                : signedIn;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private const int WtsCurrentSession = -1;
    private const int WtsUserName = 5;

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static extern bool WTSQuerySessionInformation(nint server, int sessionId, int infoClass, out nint buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);

    /// <summary>
    /// Attempts to relaunch the current executable elevated via a UAC prompt.
    /// Returns true if a new elevated process was started (the caller should exit),
    /// false if the user declined UAC or the relaunch could not be started (the
    /// caller should continue running non-elevated).
    /// </summary>
    public static bool RelaunchAsAdmin()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas",
            });
            return process is not null;
        }
        catch (Win32Exception)
        {
            // ERROR_CANCELLED: the user declined the UAC prompt.
            return false;
        }
    }
}
