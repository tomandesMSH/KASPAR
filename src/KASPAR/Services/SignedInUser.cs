using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Services;

/// <summary>
/// The user signed in to this session while KASPAR runs as somebody else. That happens when a standard user enters
/// another account's password in the UAC prompt; HKEY_CURRENT_USER is then that other account's.
/// </summary>
/// <param name="Sid">Also the name of the user's key in HKEY_USERS. Null if KASPAR cannot change that key.</param>
internal sealed partial record SignedInUser(string Name, string? Sid)
{
    private static readonly Lazy<SignedInUser?> Found = new(Find);

    /// <summary>Null in the usual case: KASPAR runs as the user who is signed in.</summary>
    public static SignedInUser? Other => Found.Value;

    private const string VolatileEnvironment = "Volatile Environment";
    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";

    /// <summary>These differ between accounts, and the ones of this process belong to the account KASPAR runs as.</summary>
    private static readonly HashSet<string> PersonalVariables = new(StringComparer.OrdinalIgnoreCase)
    {
        "APPDATA", "LOCALAPPDATA", "USERPROFILE", "USERNAME", "USERDOMAIN", "HOMEDRIVE", "HOMEPATH", "OneDrive", "TEMP", "TMP",
    };

    /// <summary>Replaces variables such as %APPDATA% the way they are for the user whose settings KASPAR changes.</summary>
    public static string Expand(string text) => Other is { Sid: { } sid }
        ? Expand(text, name => new SystemRegistryReader(sid).ReadValue(RegistryHive.CurrentUser, VolatileEnvironment, name) as string)
        : Environment.ExpandEnvironmentVariables(text);

    /// <summary>A personal variable that is not known stays as it is, because the one of another account would be wrong.</summary>
    internal static string Expand(string text, Func<string, string?> personal) => Variable().Replace(text, match =>
    {
        var name = match.Groups[1].Value;
        return (PersonalVariables.Contains(name) ? personal(name) : Environment.GetEnvironmentVariable(name)) ?? match.Value;
    });

    [GeneratedRegex("%([^%]+)%")]
    private static partial Regex Variable();

    /// <summary>The Startup folder of the user whose settings KASPAR changes.</summary>
    public static string StartupFolder() => Other is { Sid: { } sid }
        ? Expand(new SystemRegistryReader(sid).ReadValue(RegistryHive.CurrentUser, ShellFolders, "Startup") as string
            ?? @"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup")
        : Environment.GetFolderPath(Environment.SpecialFolder.Startup);

    /// <summary>The Documents folder of the user whose settings KASPAR changes.</summary>
    public static string DocumentsFolder() => Other is { Sid: { } sid }
        ? Expand(new SystemRegistryReader(sid).ReadValue(RegistryHive.CurrentUser, ShellFolders, "Personal") as string
            ?? @"%USERPROFILE%\Documents")
        : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>
    /// The profile folder of a user, or null if it is not known. Read from the settings of the PC, because the user can
    /// change the paths in their own settings, and KASPAR deletes files there with administrator rights.
    /// </summary>
    public static string? ProfileFolder(string sid) => new SystemRegistryReader().ReadValue(
        RegistryHive.LocalMachine, $@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}", "ProfileImagePath") is string path
            ? Environment.ExpandEnvironmentVariables(path)
            : null;

    // ─── Windows ────────────────────────────────────────────────────────────

    private static SignedInUser? Find()
    {
        const int userName = 5, domainName = 7; // WTS_INFO_CLASS
        if (Query(userName) is not { Length: > 0 } name)
        {
            return null;
        }
        using var self = WindowsIdentity.GetCurrent();
        try
        {
            // Not by name: a local account and one of a company can both be called Administrator.
            var sid = (SecurityIdentifier)new NTAccount(Query(domainName) ?? "", name).Translate(typeof(SecurityIdentifier));
            return sid.Equals(self.User) ? null : new SignedInUser(name, CanChange(sid.Value) ? sid.Value : null);
        }
        catch (SystemException)
        {
            // Windows cannot look the account up, for example because the server of the company is out of reach.
            return name.Equals(Environment.UserName, StringComparison.OrdinalIgnoreCase) ? null : new SignedInUser(name, null);
        }
    }

    private static bool CanChange(string sid)
    {
        try
        {
            using var key = Registry.Users.OpenSubKey(sid, writable: true);
            return key is not null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static string? Query(int infoClass)
    {
        const int currentSession = -1;
        if (!WTSQuerySessionInformation(0, currentSession, infoClass, out var buffer, out _))
        {
            return null;
        }
        try
        {
            return Marshal.PtrToStringUni(buffer);
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW")]
    private static extern bool WTSQuerySessionInformation(nint server, int sessionId, int infoClass, out nint buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(nint memory);
}
