using System.Runtime.InteropServices;
using System.Security.Principal;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// Creates local Windows accounts via netapi32 (replaces LocalAccount.exe, which shelled out to `net user`/`net localgroup`).
/// </summary>
internal static class LocalAccountManager
{
    private const int UserPrivUser = 1;
    private const int UserFlagScript = 0x0001;
    private const int UserFlagPasswordNeverExpires = 0x10000;
    private const int ErrorMemberInAlias = 1378;
    private const int MaxNameLength = 20;

    /// <summary>What is wrong with a new account's name, as a user-facing message; null if nothing is.</summary>
    public static string? CheckName(string username, string computerName)
    {
        const string forbidden = "\"/\\[]:;|=,+*?<>@";
        return username.Length == 0 ? "Enter a username."
            : username.Length > MaxNameLength ? $"Windows allows at most {MaxNameLength} characters."
            : username.Any(c => forbidden.Contains(c) || char.IsControl(c)) ? $"These characters are not allowed: {string.Join(' ', forbidden.AsEnumerable())}"
            : username.EndsWith('.') ? "The name cannot end with a dot."
            : username.Equals(computerName, StringComparison.OrdinalIgnoreCase) ? "The name of this PC cannot be used."
            : null;
    }

    public static void Create(string username, string password, bool asAdmin)
    {
        var info = new UserInfo1
        {
            usri1_name = username,
            usri1_password = password,
            usri1_password_age = 0,
            usri1_priv = UserPrivUser,
            usri1_home_dir = null,
            usri1_comment = null,
            // Like an account made in Settings. Windows would otherwise ask for a new password after 42 days.
            usri1_flags = UserFlagScript | UserFlagPasswordNeverExpires,
            usri1_script_path = null,
        };

        var status = NetUserAdd(null, 1, ref info, out var paramError);
        if (status != 0)
        {
            throw new InvalidOperationException(DescribeUserError(status, paramError));
        }

        // Unlike `net user /add`, NetUserAdd puts the account in no local group, and Windows does not offer
        // such an account on the sign-in screen.
        try
        {
            AddToGroup(username, WellKnownSidType.BuiltinUsersSid);
            if (asAdmin)
            {
                AddToGroup(username, WellKnownSidType.BuiltinAdministratorsSid);
            }
        }
        catch (Exception ex)
        {
            // Half an account cannot sign in, and its name would be taken on the next try.
            throw new InvalidOperationException(NetUserDel(null, username) == 0
                ? $"The account was not created: {ex.Message}"
                : $"The account was created, but is not complete: {ex.Message}", ex);
        }
    }

    private static void AddToGroup(string username, WellKnownSidType groupSid)
    {
        var group = LocalGroupName(groupSid);
        var member = new LocalGroupMembersInfo3 { lgrmi3_domainandname = username };
        var status = NetLocalGroupAddMembers(null, group, 3, ref member, 1);
        if (status != 0 && status != ErrorMemberInAlias)
        {
            throw new InvalidOperationException($"it could not be added to {group}: {DescribeGroupError(status)}");
        }
    }

    /// <summary>Built-in group names are translated ("Administratoren" on German Windows), so look them up by SID.</summary>
    private static string LocalGroupName(WellKnownSidType groupSid)
    {
        var account = new SecurityIdentifier(groupSid, null).Translate(typeof(NTAccount)).Value;
        return account[(account.IndexOf('\\') + 1)..]; // drop the "BUILTIN\" prefix
    }

    private static string DescribeUserError(int status, int paramError) => status switch
    {
        5 => "Access denied - run KASPAR as administrator.",
        2224 => "An account with that username already exists.",
        2202 => "That username is not valid.",
        2245 => "That password does not meet this computer's password policy.",
        87 => $"Invalid account details (field #{paramError}).",
        _ => $"Could not create the account (NetUserAdd error {status}).",
    };

    private static string DescribeGroupError(int status) => status switch
    {
        5 => "access denied.",
        1376 => "the group does not exist on this computer.",
        _ => $"NetLocalGroupAddMembers error {status}.",
    };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct UserInfo1
    {
        public string usri1_name;
        public string? usri1_password;
        public int usri1_password_age;
        public int usri1_priv;
        public string? usri1_home_dir;
        public string? usri1_comment;
        public int usri1_flags;
        public string? usri1_script_path;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LocalGroupMembersInfo3
    {
        public string lgrmi3_domainandname;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserAdd(string? servername, int level, ref UserInfo1 buf, out int parm_err);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserDel(string? servername, string username);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetLocalGroupAddMembers(string? servername, string groupname, int level, ref LocalGroupMembersInfo3 buf, int totalentries);
}
