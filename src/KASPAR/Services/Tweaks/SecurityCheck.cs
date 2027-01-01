using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

internal enum SecurityLevel
{
    Good,
    /// <summary>Fine if the user knows about it.</summary>
    Note,
    Problem,
}

/// <summary>A switch that only goes in the safe direction.</summary>
/// <param name="IsOn">How it is now. The fix turns it the other way.</param>
internal sealed record SecurityFix(bool IsOn, Action Run, bool NeedsRestart = false);

/// <param name="Fix">Null if there is nothing to change, or if KASPAR cannot do it.</param>
internal sealed record SecurityFinding(string Name, SecurityLevel Level, string Detail, SecurityFix? Fix = null);

internal sealed record SecurityPart(string Title, IReadOnlyList<SecurityFinding> Findings);

/// <summary>What Windows itself says about a kind of protection, whoever makes it.</summary>
internal enum ProtectionHealth
{
    Good = 0,
    NotMonitored = 1,
    Poor = 2,
    Snoozed = 3,
}

/// <summary>Looks for protection that is off and for settings that viruses and careless programs leave behind.</summary>
internal static class SecurityCheck
{
    internal const string Firewall = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    internal const string FirewallPolicy = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";
    internal const string AccountControl = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    internal const string RemoteDesktop = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
    internal const string RemoteDesktopPolicy = @"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services";
    internal const string SignIn = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    internal const string SecureBoot = @"SYSTEM\CurrentControlSet\Control\SecureBoot";
    internal const string DefenderExclusions = @"SOFTWARE\Microsoft\Windows Defender\Exclusions";
    internal const string DefenderExclusionsPolicy = @"SOFTWARE\Policies\Microsoft\Windows Defender\Exclusions";
    internal const string ProgramOptions = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    internal const string CommandPromptPolicy = @"Software\Policies\Microsoft\Windows\System";
    internal const string Internet = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    private const string PowerShell = @"WindowsPowerShell\v1.0\powershell.exe";
    private const int MaxRedirects = 20;

    public static IReadOnlyList<SecurityPart> Read()
    {
        var registry = new SystemRegistry();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return
        [
            new("Protection",
            [
                .. Try("Virus protection", () => [VirusProtection(Health(AntivirusProvider))]),
                .. Try("Firewall", () => [FirewallState(registry, Health(FirewallProvider))]),
                .. Try("Administrator prompt", () => [AdministratorPrompt(registry)]),
                .. Try("Secure Boot", () => SecureBootState(registry)),
            ]),
            new("Signing in",
            [
                .. Try("Remote Desktop", () => [RemoteDesktopState(registry)]),
                .. Try("Automatic sign-in", () => [AutomaticSignIn(registry)]),
            ]),
            new("Not checked for viruses", Try("Exclusions", () => Exclusions(registry))),
            new("Changed parts of Windows",
            [
                .. Try("Start of the desktop", () => DesktopStart(registry, windows)),
                .. Try("Replaced programs", () => ReplacedPrograms(registry)),
                .. Try("Tools of Windows", () => BlockedTools(registry)),
            ]),
            new("Where websites go",
            [
                .. Try("Proxy", () => Proxies(registry)),
                .. Try("Hosts file", () =>
                {
                    var path = HostsFile.PathOf(registry);
                    return Hosts(HostsFile.Read(path), lines =>
                    {
                        HostsFile.TurnOff(path, lines);
                        DnsServers.ForgetAnswers();
                    });
                }),
            ]),
        ];
    }

    /// <summary>One thing that cannot be read must not hide the others, and must not look as if it were fine.</summary>
    private static IReadOnlyList<SecurityFinding> Try(string name, Func<IReadOnlyList<SecurityFinding>> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            return [new(name, SecurityLevel.Note, $"Could not be checked: {ex.Message}")];
        }
    }

    // ─── Protection ─────────────────────────────────────────────────────────

    internal static SecurityFinding VirusProtection(ProtectionHealth? health)
    {
        const string name = "Virus protection";
        return health switch
        {
            ProtectionHealth.Good => new(name, SecurityLevel.Good, "On and up to date"),
            ProtectionHealth.Poor or ProtectionHealth.Snoozed =>
                new(name, SecurityLevel.Problem, "Off or out of date. Open Windows Security below to see what is wrong."),
            _ => new(name, SecurityLevel.Note, "Windows does not say whether it is on. Look in Windows Security below."),
        };
    }

    /// <param name="health">Also good if another firewall does the work.</param>
    internal static SecurityFinding FirewallState(IRegistry registry, ProtectionHealth? health)
    {
        const string name = "Firewall";
        // Two names for the same network: the older policy calls private networks Standard.
        (string Network, string Key, string[] Policies)[] all =
        [
            ("company", "DomainProfile", ["DomainProfile"]),
            ("private", "StandardProfile", ["StandardProfile", "PrivateProfile"]),
            ("public", "PublicProfile", ["PublicProfile"]),
        ];
        var off = all
            .Select(p => (p.Network, Policy: p.Policies.Select(k => Number(registry, $@"{FirewallPolicy}\{k}", "EnableFirewall")).FirstOrDefault(v => v is not null),
                Own: Number(registry, $@"{Firewall}\{p.Key}", "EnableFirewall")))
            .Where(p => (p.Policy ?? p.Own) == 0)
            .ToList();
        if (off.Count == 0)
        {
            return new(name, SecurityLevel.Good, "On for all networks");
        }
        if (health == ProtectionHealth.Good)
        {
            return new(name, SecurityLevel.Good, "The one of Windows is off, but another program does its work");
        }
        var detail = $"Off for {string.Join(" and ", off.Select(p => p.Network))} networks, so other devices there can reach this PC.";
        return off.Any(p => p.Policy == 0)
            ? new(name, SecurityLevel.Problem, detail + " A policy turned it off, so it cannot be turned on here.")
            : new(name, SecurityLevel.Problem, detail, new(false, () => Check("netsh.exe", "advfirewall set allprofiles state on")));
    }

    internal static SecurityFinding AdministratorPrompt(IRegistry registry)
    {
        const string name = "Administrator prompt";
        const int defaultPrompt = 5;
        var isOff = Number(registry, AccountControl, "EnableLUA") == 0;
        var isSilent = Number(registry, AccountControl, "ConsentPromptBehaviorAdmin") == 0;
        if (!isOff && !isSilent)
        {
            return new(name, SecurityLevel.Good, "Windows asks before a program gets administrator rights");
        }
        return new(name, SecurityLevel.Problem,
            "Windows does not ask, so every program you start can get administrator rights and change everything.",
            new(false, () =>
            {
                if (isSilent)
                {
                    registry.WriteValue(RegistryHive.LocalMachine, AccountControl, "ConsentPromptBehaviorAdmin", defaultPrompt);
                }
                if (isOff)
                {
                    registry.WriteValue(RegistryHive.LocalMachine, AccountControl, "EnableLUA", 1);
                }
            }, NeedsRestart: isOff));
    }

    /// <summary>Nothing for an old PC that does not have it.</summary>
    internal static IReadOnlyList<SecurityFinding> SecureBootState(IRegistryReader registry)
    {
        const string name = "Secure Boot";
        return Number(registry, $@"{SecureBoot}\State", "UEFISecureBootEnabled") switch
        {
            null => [],
            0 => [new(name, SecurityLevel.Note, "Off, so a virus could start before Windows. It is turned on in the BIOS. "
                + "Save your BitLocker recovery key first, see Drives & BitLocker.")],
            _ => registry.ReadValue(RegistryHive.LocalMachine, $@"{SecureBoot}\Servicing", "UEFICA2023Status") switch
            {
                "NotStarted" or "InProgress" => [new(name, SecurityLevel.Note,
                    "On, but the new certificates from 2023 are not installed yet, and the old ones expired in 2026. Windows still starts. "
                    + "Install all Windows updates and the newest BIOS from the maker of the PC.")],
                "Updated" => [new(name, SecurityLevel.Good, "On, with the new certificates from 2023")],
                _ => [new(name, SecurityLevel.Good, "On")],
            },
        };
    }

    // ─── Signing in ─────────────────────────────────────────────────────────

    internal static SecurityFinding RemoteDesktopState(IRegistry registry)
    {
        const string name = "Remote Desktop";
        var policy = Number(registry, RemoteDesktopPolicy, "fDenyTSConnections");
        if ((policy ?? Number(registry, RemoteDesktop, "fDenyTSConnections")) != 0)
        {
            return new(name, SecurityLevel.Good, "Off");
        }
        const string detail = "On: whoever knows a name and password of this PC can use it from another one. Turn it off if you do not need that.";
        return policy == 0
            ? new(name, SecurityLevel.Note, "On, because a policy says so")
            : new(name, SecurityLevel.Note, detail,
                new(true, () => registry.WriteValue(RegistryHive.LocalMachine, RemoteDesktop, "fDenyTSConnections", 1)));
    }

    /// <summary>The password itself never leaves this function.</summary>
    internal static SecurityFinding AutomaticSignIn(IRegistry registry)
    {
        const string name = "Automatic sign-in";
        var isOn = registry.ReadValue(RegistryHive.LocalMachine, SignIn, "AutoAdminLogon") is "1" or 1;
        var isReadable = registry.ReadValue(RegistryHive.LocalMachine, SignIn, "DefaultPassword") is string { Length: > 0 };
        if (isReadable)
        {
            return new(name, SecurityLevel.Problem,
                (isOn ? "On, and the password is saved as readable text that every program can read."
                    : "Off, but a password is still saved as readable text that every program can read.")
                + " Turning this off deletes it. Make sure that you know your password, because Windows will ask for it.",
                new(true, () =>
                {
                    registry.WriteValue(RegistryHive.LocalMachine, SignIn, "AutoAdminLogon", "0");
                    registry.DeleteValue(RegistryHive.LocalMachine, SignIn, "DefaultPassword");
                }));
        }
        return isOn
            ? new(name, SecurityLevel.Note, "On: whoever turns on this PC can use your account")
            : new(name, SecurityLevel.Good, "Off");
    }

    // ─── Exclusions of Microsoft Defender ───────────────────────────────────

    private static readonly (string Key, string Parameter, string Kind)[] ExclusionKinds =
    [
        ("Paths", "ExclusionPath", "File or folder"),
        ("Extensions", "ExclusionExtension", "All files with this ending"),
        ("Processes", "ExclusionProcess", "Everything this program opens"),
    ];

    internal static IReadOnlyList<SecurityFinding> Exclusions(IRegistry registry)
    {
        var findings = new List<SecurityFinding>();
        foreach (var (key, parameter, kind) in ExclusionKinds)
        {
            var byPolicy = registry.ValueNames(RegistryHive.LocalMachine, $@"{DefenderExclusionsPolicy}\{key}");
            var all = registry.ValueNames(RegistryHive.LocalMachine, $@"{DefenderExclusions}\{key}")
                .Union(byPolicy, StringComparer.OrdinalIgnoreCase)
                .Where(n => n.Length > 0);
            foreach (var value in all)
            {
                var isRisky = IsRisky(key, value);
                var detail = kind + (isRisky ? ". Viruses often hide like this." : "");
                findings.Add(byPolicy.Contains(value, StringComparer.OrdinalIgnoreCase)
                    ? new(value, isRisky ? SecurityLevel.Problem : SecurityLevel.Note, $"{detail.TrimEnd('.')}. Set by a policy, so it cannot be removed here")
                    : new(value, isRisky ? SecurityLevel.Problem : SecurityLevel.Note, detail,
                        new(true, () => RemoveExclusion(registry, key, parameter, value))));
            }
        }
        return findings.Count > 0
            ? findings.OrderByDescending(f => f.Level).ToList()
            : [new("Exclusions", SecurityLevel.Good, "None. Microsoft Defender checks everything")];
    }

    private static readonly string[] CodeEndings = ["exe", "dll", "com", "scr", "msi", "bat", "cmd", "ps1", "vbs", "js", "lnk", "sys"];
    private static readonly string[] CommonTools =
        ["powershell.exe", "pwsh.exe", "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "explorer.exe", "svchost.exe"];

    /// <summary>Defender keeps variables as they were typed. Which drive or user they mean does not matter here.</summary>
    private static readonly (string Variable, string Folder)[] KnownFolders =
    [
        ("%systemdrive%", "c:"), ("%systemroot%", @"c:\windows"), ("%windir%", @"c:\windows"),
        ("%programdata%", @"c:\programdata"), ("%allusersprofile%", @"c:\programdata"), ("%public%", @"c:\users\public"),
        ("%userprofile%", @"c:\users\me"), ("%appdata%", @"c:\users\me\appdata\roaming"), ("%localappdata%", @"c:\users\me\appdata\local"),
        ("%temp%", @"c:\users\me\appdata\local\temp"), ("%tmp%", @"c:\users\me\appdata\local\temp"),
    ];

    /// <summary>A whole drive, a folder every program can write to, or the kinds of files viruses are made of.</summary>
    internal static bool IsRisky(string key, string value)
    {
        var text = KnownFolders.Aggregate(value.Trim().ToLowerInvariant().Replace('/', '\\'), (t, f) => t.Replace(f.Variable, f.Folder))
            .TrimEnd('*', '.', '\\');
        var name = text[(text.LastIndexOf('\\') + 1)..];
        // All programs of a folder are as good as the folder itself.
        var folder = name.StartsWith("*.") && CodeEndings.Contains(name[2..]) ? text[..^name.Length].TrimEnd('\\') : text;
        return key switch
        {
            "Extensions" => text.Length == 0 || CodeEndings.Contains(text.TrimStart('*', '.')),
            "Processes" => CommonTools.Contains(name) || (value.Contains('*') && IsRiskyFolder(folder)),
            _ => IsRiskyFolder(folder),
        };
    }

    /// <param name="folder">In small letters and without a backslash at the end.</param>
    private static bool IsRiskyFolder(string folder)
    {
        if (folder.Length <= 2)
        {
            return true; // a drive, or everything
        }
        var parts = folder.Split('\\');
        return parts is [[_, ':'], "windows" or "users" or "programdata"] or [[_, ':'], "windows", "system32"]
            // All files of a user, with the downloads and everything programs save.
            or [[_, ':'], "users", _]
            or [.., "appdata"] or [.., "appdata", "local" or "roaming" or "locallow"] or [.., "downloads"]
            || parts[1..].Contains("temp") || $@"{folder}\".Contains(@"\users\public\");
    }

    private static void RemoveExclusion(IRegistry registry, string key, string parameter, string value)
    {
        var code = SystemCommand.Run(PowerShell, RemoveExclusionArguments(parameter, value), TimeSpan.FromMinutes(2));
        // Defender can refuse without an error, for example if an organization protects the list.
        if (registry.ValueNames(RegistryHive.LocalMachine, $@"{DefenderExclusions}\{key}").Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Microsoft Defender did not remove it (code {code}).");
        }
    }

    /// <summary>The name comes from whoever made the exclusion, so it is passed in a form that cannot contain a command.</summary>
    internal static string RemoveExclusionArguments(string parameter, string value)
    {
        static string Encode(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));
        // Named with its folder, because KASPAR started from PowerShell 7 would look for modules in other places first.
        return "-NoProfile -NonInteractive -EncodedCommand " + Encode(
            "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; "
            + @"Import-Module $PSHOME\Modules\Defender; "
            + $"Remove-MpPreference -{parameter} ([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{Encode(value)}')))");
    }

    // ─── Changed parts of Windows ───────────────────────────────────────────

    /// <summary>What Windows starts at sign-in, before everything that Startup Apps lists.</summary>
    /// <param name="windows">The folder of Windows.</param>
    internal static IReadOnlyList<SecurityFinding> DesktopStart(IRegistry registry, string windows)
    {
        const string advice = " Viruses do this, and a few programs for companies. Turning it off goes back to the one of Windows.";
        var findings = new List<SecurityFinding>();

        if (registry.ReadValue(RegistryHive.LocalMachine, SignIn, "Shell") is string { Length: > 0 } shell
            && !IsOnly(shell, $@"{windows}\explorer.exe", windows))
        {
            findings.Add(new("Desktop of all users", SecurityLevel.Problem, $"Windows starts {shell} instead of its own desktop." + advice,
                new(true, () => registry.WriteValue(RegistryHive.LocalMachine, SignIn, "Shell", "explorer.exe"))));
        }
        // Missing on a normal PC; each of them wins over the one of all users.
        foreach (var (name, path) in new[] { ("Desktop of this user", SignIn), ("Desktop of this user, set like a policy", AccountControl) })
        {
            if (registry.ReadValue(RegistryHive.CurrentUser, path, "Shell") is string { Length: > 0 } own
                && !IsOnly(own, $@"{windows}\explorer.exe", windows))
            {
                findings.Add(new(name, SecurityLevel.Problem, $"Windows starts {own} instead of its own desktop." + advice,
                    new(true, () => registry.DeleteValue(RegistryHive.CurrentUser, path, "Shell"))));
            }
        }

        var userinit = $@"{windows}\system32\userinit.exe";
        if (registry.ReadValue(RegistryHive.LocalMachine, SignIn, "Userinit") is string { Length: > 0 } programs
            && !IsOnly(programs, userinit, windows))
        {
            findings.Add(new("Programs at sign-in", SecurityLevel.Problem,
                $"Windows starts {programs} at every sign-in, and not just its own userinit.exe." + advice,
                // With the comma at the end, as Windows itself writes it.
                new(true, () => registry.WriteValue(RegistryHive.LocalMachine, SignIn, "Userinit", userinit + ","))));
        }
        return findings.Count > 0 ? findings : [new("Start of the desktop", SecurityLevel.Good, "Nothing else starts in its place")];
    }

    /// <summary>Whether a list with commas has this program of Windows and nothing else, however its path is written.</summary>
    private static bool IsOnly(string list, string program, string windows)
    {
        var all = list.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim('"')
                .Replace("%SystemRoot%", windows, StringComparison.OrdinalIgnoreCase)
                .Replace("%windir%", windows, StringComparison.OrdinalIgnoreCase));
        // Without a folder Windows looks in its own ones first.
        return all.All(p => p.Equals(program, StringComparison.OrdinalIgnoreCase)
            || p.Equals(program[(program.LastIndexOf('\\') + 1)..], StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>They can be opened before anybody signs in, so whatever replaces them gets in without a password.</summary>
    private static readonly string[] SignInScreenPrograms =
        ["sethc.exe", "utilman.exe", "osk.exe", "magnify.exe", "narrator.exe", "displayswitch.exe", "atbroker.exe"];

    /// <summary>A setting for developers: Windows starts the "debugger" and hands it the program that was meant.</summary>
    internal static IReadOnlyList<SecurityFinding> ReplacedPrograms(IRegistry registry)
    {
        var findings = new List<SecurityFinding>();
        foreach (var program in registry.SubKeyNames(RegistryHive.LocalMachine, ProgramOptions))
        {
            var path = $@"{ProgramOptions}\{program}";
            if (registry.ReadValue(RegistryHive.LocalMachine, path, "Debugger") is not string debugger || string.IsNullOrWhiteSpace(debugger))
            {
                continue;
            }
            var isAtSignIn = SignInScreenPrograms.Contains(program, StringComparer.OrdinalIgnoreCase);
            findings.Add(new(program, isAtSignIn ? SecurityLevel.Problem : SecurityLevel.Note,
                $"Windows starts {debugger} instead. " + (isAtSignIn
                    ? "This one can be opened without signing in, so somebody may use it to get into this PC."
                    : "Some tools do this to replace or block a program, and so do viruses. Turn it off if you do not know it."),
                new(true, () => registry.DeleteValue(RegistryHive.LocalMachine, path, "Debugger"))));
        }
        return findings.Count > 0
            ? findings.OrderByDescending(f => f.Level).ToList()
            : [new("Replaced programs", SecurityLevel.Good, "None. Every program starts itself")];
    }

    /// <summary>Viruses block these so that nobody can stop them.</summary>
    internal static IReadOnlyList<SecurityFinding> BlockedTools(IRegistry registry)
    {
        (string Tool, string Path, string Name)[] all =
        [
            ("Task Manager", AccountControl, "DisableTaskMgr"),
            ("Registry Editor", AccountControl, "DisableRegistryTools"),
            ("Command Prompt", CommandPromptPolicy, "DisableCMD"),
        ];
        var findings = new List<SecurityFinding>();
        foreach (var (tool, path, name) in all)
        {
            var hives = new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine }
                .Where(h => registry.ReadValue(h, path, name) is int and not 0).ToList();
            if (hives.Count > 0)
            {
                findings.Add(new($"{tool} is blocked", SecurityLevel.Note,
                    "Viruses do this so that nobody can stop them. An organization can do it too, and then the block comes back.",
                    new(true, () => hives.ForEach(h => registry.DeleteValue(h, path, name)))));
            }
        }
        return findings.Count > 0
            ? findings : [new("Tools of Windows", SecurityLevel.Good, "Task Manager, Registry Editor and Command Prompt are not blocked")];
    }

    // ─── Where websites go ──────────────────────────────────────────────────

    internal static IReadOnlyList<SecurityFinding> Proxies(IRegistry registry)
    {
        const string advice = " A company or a filter program may need this. If you do not know it, turn it off.";
        var findings = new List<SecurityFinding>();
        if (registry.ReadValue(RegistryHive.CurrentUser, Internet, "ProxyEnable") is 1
            && registry.ReadValue(RegistryHive.CurrentUser, Internet, "ProxyServer") is string { Length: > 0 } server)
        {
            findings.Add(new("Proxy server", SecurityLevel.Note,
                $"Websites go through {server}, which can see which ones you open." + advice,
                new(true, () =>
                {
                    registry.WriteValue(RegistryHive.CurrentUser, Internet, "ProxyEnable", 0);
                    TellPrograms();
                })));
        }
        if (registry.ReadValue(RegistryHive.CurrentUser, Internet, "AutoConfigURL") is string { Length: > 0 } script)
        {
            findings.Add(new("Proxy script", SecurityLevel.Note,
                $"The script {script} decides where websites go." + advice + " Note the address first if you may want it back.",
                new(true, () =>
                {
                    registry.DeleteValue(RegistryHive.CurrentUser, Internet, "AutoConfigURL");
                    TellPrograms();
                })));
        }
        return findings.Count > 0 ? findings : [new("Proxy", SecurityLevel.Good, "None. Websites are opened directly")];
    }

    internal static IReadOnlyList<SecurityFinding> Hosts(IReadOnlyList<HostsLine> lines, Action<IReadOnlyList<HostsLine>> turnOff)
    {
        var findings = new List<SecurityFinding>();
        var redirects = lines.Where(l => !l.Blocks).DistinctBy(l => l.Text).OrderBy(l => l.IsLocal).ToList();
        foreach (var line in redirects.Take(MaxRedirects))
        {
            findings.Add(new(string.Join(" ", line.Names), line.IsLocal ? SecurityLevel.Note : SecurityLevel.Problem,
                $"The hosts file sends this to {line.Address}, "
                + (line.IsLocal ? "a device in your own network." : "which may be a fake website. Turn it off if you did not set this up."),
                new(true, () => turnOff([line]))));
        }
        if (redirects.Count > MaxRedirects)
        {
            findings.Add(new("More redirects", SecurityLevel.Note, $"The hosts file has {redirects.Count - MaxRedirects} more. Turn off some of these to see them."));
        }

        var blocking = lines.Where(l => l.Blocks).ToList();
        var updates = blocking.Where(l => l.Names.Any(IsNeededForUpdates)).ToList();
        if (updates.Count > 0)
        {
            findings.Add(new("Blocked Microsoft addresses", SecurityLevel.Note,
                $"The hosts file blocks {updates.SelectMany(l => l.Names).First(IsNeededForUpdates)}"
                + (updates.Count > 1 ? $" and {updates.Count - 1} more" : "")
                + ". Privacy tools do this, and so do viruses. Updates of Windows and Microsoft Defender can fail.",
                new(true, () => turnOff(updates))));
        }
        var others = blocking.Except(updates).SelectMany(l => l.Names).Count(n => !IsThisPc(n));
        if (others > 0)
        {
            findings.Add(new("Blocked names", SecurityLevel.Good,
                $"The hosts file blocks {others} name{(others == 1 ? "" : "s")}, as ad blockers do"));
        }
        return findings.Count > 0 ? findings : [new("Hosts file", SecurityLevel.Good, "Sends no website elsewhere")];
    }

    private static bool IsNeededForUpdates(string name) =>
        new[] { "microsoft.com", "windowsupdate.com", "windows.com" }.Any(d =>
            name.Equals(d, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + d, StringComparison.OrdinalIgnoreCase));

    private static bool IsThisPc(string name) =>
        name.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || name.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);

    // ─── Windows ────────────────────────────────────────────────────────────

    private static int? Number(IRegistryReader registry, string path, string name) =>
        registry.ReadValue(RegistryHive.LocalMachine, path, name) as int?;

    private static void Check(string tool, string arguments)
    {
        if (SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(1)) is var code && code != 0)
        {
            throw new InvalidOperationException($"{tool} {arguments} failed (error {code}).");
        }
    }

    private const int FirewallProvider = 1, AntivirusProvider = 4; // WSC_SECURITY_PROVIDER

    /// <summary>Null if Windows does not know, for example on a server, which has no Security Center.</summary>
    internal static ProtectionHealth? Health(int provider)
    {
        try
        {
            // 1 means that the service is not running. The answer is always Poor then.
            return WscGetSecurityProviderHealth(provider, out var health) == 0 ? health : null;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Running programs would otherwise use the old proxy until they are started again.</summary>
    private static void TellPrograms()
    {
        const int refresh = 37, settingsChanged = 39;
        InternetSetOption(0, settingsChanged, 0, 0);
        InternetSetOption(0, refresh, 0, 0);
    }

    [DllImport("wscapi.dll")]
    private static extern int WscGetSecurityProviderHealth(int providers, out ProtectionHealth health);

    [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(nint internet, int option, nint buffer, int length);
}
