using System.Text;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public class SecurityCheckTests
{
    private readonly FakeRegistry _registry = new();

    private void Pc(string path, string name, object value) => _registry.Values[(RegistryHive.LocalMachine, path, name)] = value;
    private object? Pc(string path, string name) => _registry.ReadValue(RegistryHive.LocalMachine, path, name);

    [Fact]
    public void Virus_protection_is_what_Windows_says()
    {
        Assert.Equal(SecurityLevel.Good, SecurityCheck.VirusProtection(ProtectionHealth.Good).Level);
        Assert.Equal(SecurityLevel.Problem, SecurityCheck.VirusProtection(ProtectionHealth.Poor).Level);
        Assert.Equal(SecurityLevel.Problem, SecurityCheck.VirusProtection(ProtectionHealth.Snoozed).Level);
        Assert.Equal(SecurityLevel.Note, SecurityCheck.VirusProtection(null).Level);
    }

    [Fact]
    public void Firewall_is_a_problem_only_if_nobody_does_its_work()
    {
        Assert.Equal(SecurityLevel.Good, SecurityCheck.FirewallState(_registry, null).Level);

        Pc($@"{SecurityCheck.Firewall}\PublicProfile", "EnableFirewall", 0);
        var off = SecurityCheck.FirewallState(_registry, ProtectionHealth.Poor);
        Assert.Equal(SecurityLevel.Problem, off.Level);
        Assert.StartsWith("Off for public networks", off.Detail);
        Assert.NotNull(off.Fix);
        Assert.Equal(SecurityLevel.Good, SecurityCheck.FirewallState(_registry, ProtectionHealth.Good).Level);

        Pc($@"{SecurityCheck.FirewallPolicy}\PublicProfile", "EnableFirewall", 1);
        Assert.Equal(SecurityLevel.Good, SecurityCheck.FirewallState(_registry, null).Level);

        Pc($@"{SecurityCheck.FirewallPolicy}\PrivateProfile", "EnableFirewall", 0);
        var byPolicy = SecurityCheck.FirewallState(_registry, null);
        Assert.StartsWith("Off for private networks", byPolicy.Detail);
        Assert.Null(byPolicy.Fix);
    }

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData(1, 5, false, false)]
    [InlineData(0, 5, true, true)]
    [InlineData(1, 0, true, false)]
    [InlineData(0, 0, true, true)]
    public void Administrator_prompt_is_turned_on(int? enabled, int? prompt, bool isProblem, bool needsRestart)
    {
        if (enabled is { } e) Pc(SecurityCheck.AccountControl, "EnableLUA", e);
        if (prompt is { } p) Pc(SecurityCheck.AccountControl, "ConsentPromptBehaviorAdmin", p);

        var finding = SecurityCheck.AdministratorPrompt(_registry);
        Assert.Equal(isProblem, finding.Level == SecurityLevel.Problem);
        Assert.Equal(isProblem, finding.Fix is not null);
        Assert.Equal(needsRestart, finding.Fix?.NeedsRestart ?? false);

        finding.Fix?.Run();
        Assert.Equal(SecurityLevel.Good, SecurityCheck.AdministratorPrompt(_registry).Level);
    }

    [Fact]
    public void Secure_Boot_says_whether_its_certificates_are_new()
    {
        Assert.Empty(SecurityCheck.SecureBootState(_registry));
        Pc($@"{SecurityCheck.SecureBoot}\State", "UEFISecureBootEnabled", 0);
        Assert.Equal(SecurityLevel.Note, Assert.Single(SecurityCheck.SecureBootState(_registry)).Level);
        Pc($@"{SecurityCheck.SecureBoot}\State", "UEFISecureBootEnabled", 1);
        Assert.Equal("On", Assert.Single(SecurityCheck.SecureBootState(_registry)).Detail);
        Pc($@"{SecurityCheck.SecureBoot}\Servicing", "UEFICA2023Status", "InProgress");
        Assert.Equal(SecurityLevel.Note, Assert.Single(SecurityCheck.SecureBootState(_registry)).Level);
        Pc($@"{SecurityCheck.SecureBoot}\Servicing", "UEFICA2023Status", "Updated");
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.SecureBootState(_registry)).Level);
    }

    [Fact]
    public void Remote_Desktop_can_be_turned_off_unless_a_policy_decides()
    {
        Assert.Equal("Off", SecurityCheck.RemoteDesktopState(_registry).Detail);
        Pc(SecurityCheck.RemoteDesktop, "fDenyTSConnections", 0);
        SecurityCheck.RemoteDesktopState(_registry).Fix!.Run();
        Assert.Equal("Off", SecurityCheck.RemoteDesktopState(_registry).Detail);

        Pc(SecurityCheck.RemoteDesktopPolicy, "fDenyTSConnections", 0);
        var byPolicy = SecurityCheck.RemoteDesktopState(_registry);
        Assert.Equal(SecurityLevel.Note, byPolicy.Level);
        Assert.Null(byPolicy.Fix);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    public void A_readable_password_is_deleted_and_never_shown(string automatic)
    {
        Pc(SecurityCheck.SignIn, "AutoAdminLogon", automatic);
        Pc(SecurityCheck.SignIn, "DefaultPassword", "hunter2");

        var finding = SecurityCheck.AutomaticSignIn(_registry);
        Assert.Equal(SecurityLevel.Problem, finding.Level);
        Assert.DoesNotContain("hunter2", finding.ToString());

        finding.Fix!.Run();
        Assert.Null(Pc(SecurityCheck.SignIn, "DefaultPassword"));
        Assert.Equal("0", Pc(SecurityCheck.SignIn, "AutoAdminLogon"));
        Assert.Equal(SecurityLevel.Good, SecurityCheck.AutomaticSignIn(_registry).Level);
    }

    [Fact]
    public void Automatic_sign_in_without_a_readable_password_is_only_a_note()
    {
        Pc(SecurityCheck.SignIn, "AutoAdminLogon", "1");
        var finding = SecurityCheck.AutomaticSignIn(_registry);
        Assert.Equal(SecurityLevel.Note, finding.Level);
        Assert.Null(finding.Fix);
    }

    [Fact]
    public void Exclusions_are_listed_with_the_risky_ones_first()
    {
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.Exclusions(_registry)).Level);

        Pc($@"{SecurityCheck.DefenderExclusions}\Paths", @"D:\Games", 0);
        Pc($@"{SecurityCheck.DefenderExclusions}\Paths", @"C:\Users\me\AppData\Local\Temp\x", 0);
        Pc($@"{SecurityCheck.DefenderExclusionsPolicy}\Extensions", "exe", "0");

        var found = SecurityCheck.Exclusions(_registry);
        Assert.Equal([@"C:\Users\me\AppData\Local\Temp\x", "exe", @"D:\Games"], found.Select(f => f.Name));
        Assert.Equal("All files with this ending. Viruses often hide like this. Set by a policy, so it cannot be removed here", found[1].Detail);
        Assert.Null(found[1].Fix);
        Assert.Equal("File or folder", found[2].Detail);
        Assert.NotNull(found[2].Fix);
    }

    [Theory]
    [InlineData("Paths", @"C:\", true)]
    [InlineData("Paths", @"c:\*", true)]
    [InlineData("Paths", @"C:\Windows\", true)]
    [InlineData("Paths", @"C:\Users\me\AppData\Roaming", true)]
    [InlineData("Paths", @"C:\Users\me\AppData\Roaming\Editor", false)]
    [InlineData("Paths", @"C:\Program Files\Editor", false)]
    [InlineData("Paths", @"C:\Template", false)]
    [InlineData("Paths", @"%SystemDrive%\", true)]
    [InlineData("Paths", "%windir%", true)]
    [InlineData("Paths", "%LocalAppData%", true)]
    [InlineData("Paths", @"%TEMP%\x", true)]
    [InlineData("Paths", @"%ProgramData%\Editor", false)]
    [InlineData("Paths", @"C:\Users\me", true)]
    [InlineData("Paths", @"C:\Users\*\", true)]
    [InlineData("Paths", @"C:\Users\me\source", false)]
    [InlineData("Paths", "C:/Users/me/Downloads/", true)]
    [InlineData("Paths", @"C:\Users\me\Downloads\*.exe", true)]
    [InlineData("Paths", @"D:\Games\*.exe", false)]
    [InlineData("Paths", "*.*", true)]
    [InlineData("Extensions", "*", true)]
    [InlineData("Extensions", "*.dll", true)]
    [InlineData("Processes", "*.exe", true)]
    [InlineData("Processes", "*", true)]
    [InlineData("Processes", @"%AppData%\*", true)]
    [InlineData("Processes", @"D:\Games\*", false)]
    [InlineData("Extensions", ".EXE", true)]
    [InlineData("Extensions", "log", false)]
    [InlineData("Processes", @"C:\Windows\System32\cmd.exe", true)]
    [InlineData("Processes", "devenv.exe", false)]
    public void Knows_risky_exclusions(string kind, string value, bool isRisky) =>
        Assert.Equal(isRisky, SecurityCheck.IsRisky(kind, value));

    [Fact]
    public void The_name_of_an_exclusion_cannot_be_a_command()
    {
        const string name = "'; calc #\" \u2019; calc";
        var script = Encoding.Unicode.GetString(Convert.FromBase64String(
            SecurityCheck.RemoveExclusionArguments("ExclusionPath", name).Split(' ')[^1]));
        Assert.DoesNotContain("calc", script);
        Assert.Contains(Convert.ToBase64String(Encoding.Unicode.GetBytes(name)), script);
        Assert.Contains("Remove-MpPreference -ExclusionPath (", script);
    }

    [Fact]
    public void A_proxy_counts_only_while_it_is_on()
    {
        void Mine(string name, object value) => _registry.Values[(RegistryHive.CurrentUser, SecurityCheck.Internet, name)] = value;
        Mine("ProxyServer", "127.0.0.1:8080");
        Mine("ProxyEnable", 0);
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.Proxies(_registry)).Level);

        Mine("ProxyEnable", 1);
        Mine("AutoConfigURL", "http://example.com/a.pac");
        var found = SecurityCheck.Proxies(_registry);
        Assert.Equal(["Proxy server", "Proxy script"], found.Select(f => f.Name));
        Assert.Contains("127.0.0.1:8080", found[0].Detail);
        Assert.Contains("http://example.com/a.pac", found[1].Detail);
    }

    private const string Windows = @"C:\Windows";

    [Theory]
    [InlineData("explorer.exe", @"C:\Windows\system32\userinit.exe,")]
    [InlineData(@"%windir%\Explorer.exe", @"%SystemRoot%\System32\userinit.exe")]
    [InlineData("\"C:\\Windows\\explorer.exe\"", "userinit.exe,")]
    public void The_desktop_of_Windows_is_fine_however_it_is_written(string shell, string userinit)
    {
        Pc(SecurityCheck.SignIn, "Shell", shell);
        Pc(SecurityCheck.SignIn, "Userinit", userinit);
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.DesktopStart(_registry, Windows)).Level);
    }

    [Fact]
    public void A_replaced_desktop_is_found_and_goes_back_to_the_one_of_Windows()
    {
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.DesktopStart(_registry, Windows)).Level);

        Pc(SecurityCheck.SignIn, "Shell", @"explorer.exe, C:\ProgramData\bad.exe");
        Pc(SecurityCheck.SignIn, "Userinit", @"C:\Windows\system32\userinit.exe,C:\Temp\userinit.exe");
        _registry.Values[(RegistryHive.CurrentUser, SecurityCheck.SignIn, "Shell")] = "bad.exe";
        _registry.Values[(RegistryHive.CurrentUser, SecurityCheck.AccountControl, "Shell")] = "bad.exe";

        var found = SecurityCheck.DesktopStart(_registry, Windows);
        Assert.Equal(4, found.Count);
        Assert.All(found, f => Assert.Equal(SecurityLevel.Problem, f.Level));
        Assert.Equal(4, found.Select(f => f.Name).Distinct().Count());
        Assert.Contains(@"C:\ProgramData\bad.exe", found[0].Detail);

        foreach (var finding in found) finding.Fix!.Run();
        Assert.Equal("explorer.exe", Pc(SecurityCheck.SignIn, "Shell"));
        Assert.Equal(@"C:\Windows\system32\userinit.exe,", Pc(SecurityCheck.SignIn, "Userinit"));
        Assert.DoesNotContain(_registry.Values.Keys, k => k.Item1 == RegistryHive.CurrentUser);
    }

    [Fact]
    public void A_replaced_program_of_the_sign_in_screen_is_a_problem_and_others_are_a_note()
    {
        Pc($@"{SecurityCheck.ProgramOptions}\notepad.exe", "UseFilter", 1);
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.ReplacedPrograms(_registry)).Level);

        Pc($@"{SecurityCheck.ProgramOptions}\taskmgr.exe", "Debugger", @"C:\Tools\procexp64.exe");
        Pc($@"{SecurityCheck.ProgramOptions}\SetHC.exe", "Debugger", "cmd.exe");
        Pc($@"{SecurityCheck.ProgramOptions}\SetHC.exe", "GlobalFlag", 0);

        var found = SecurityCheck.ReplacedPrograms(_registry);
        Assert.Equal([("SetHC.exe", SecurityLevel.Problem), ("taskmgr.exe", SecurityLevel.Note)], found.Select(f => (f.Name, f.Level)));
        Assert.StartsWith(@"Windows starts C:\Tools\procexp64.exe instead.", found[1].Detail);

        found[0].Fix!.Run();
        Assert.Equal("taskmgr.exe", Assert.Single(SecurityCheck.ReplacedPrograms(_registry)).Name);
        Assert.Equal(0, Pc($@"{SecurityCheck.ProgramOptions}\SetHC.exe", "GlobalFlag"));
    }

    [Fact]
    public void A_blocked_tool_is_unblocked_for_this_user_and_for_all()
    {
        Pc(SecurityCheck.AccountControl, "DisableRegistryTools", 0);
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.BlockedTools(_registry)).Level);

        Pc(SecurityCheck.AccountControl, "DisableTaskMgr", 1);
        _registry.Values[(RegistryHive.CurrentUser, SecurityCheck.AccountControl, "DisableTaskMgr")] = 1;
        _registry.Values[(RegistryHive.CurrentUser, SecurityCheck.CommandPromptPolicy, "DisableCMD")] = 2;

        var found = SecurityCheck.BlockedTools(_registry);
        Assert.Equal(["Task Manager is blocked", "Command Prompt is blocked"], found.Select(f => f.Name));
        foreach (var finding in found) finding.Fix!.Run();
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.BlockedTools(_registry)).Level);
    }

    private const string HostsText = "\u00EF\u00BB\u00BF127.0.0.1 localhost\r\n"
        + "# 10.0.0.1 comment.example.com\r\n"
        + "  203.0.113.7\tbank.example.com www.bank.example.com # mine\r\n"
        + "192.168.1.5 nas\r\n"
        + "0.0.0.0 ads.example.com\r\n"
        + "0.0.0.0 update.microsoft.com\r\n"
        + "0.0.0.0 notmicrosoft.com\r\n"
        + "not an address\r\n"
        + "172.32.0.1 outside";

    [Fact]
    public void Hosts_file_tells_redirects_from_blocked_names()
    {
        var found = SecurityCheck.Hosts(HostsFile.Parse(HostsText), _ => { });

        Assert.Equal(
        [
            ("bank.example.com www.bank.example.com", SecurityLevel.Problem),
            ("outside", SecurityLevel.Problem),
            ("nas", SecurityLevel.Note),
            ("Blocked Microsoft addresses", SecurityLevel.Note),
            ("Blocked names", SecurityLevel.Good),
        ], found.Select(f => (f.Name, f.Level)));
        Assert.Contains("blocks update.microsoft.com.", found[3].Detail);
        Assert.Contains("blocks 2 names", found[4].Detail);
        Assert.Equal(SecurityLevel.Good, Assert.Single(SecurityCheck.Hosts(HostsFile.Parse("127.0.0.1 localhost"), _ => { })).Level);
    }

    [Fact]
    public void Turning_a_line_off_keeps_every_other_byte()
    {
        var file = Path.GetTempFileName();
        try
        {
            // A comment in an old encoding is not valid UTF-8.
            var text = HostsText + "\r\n# caf\u00E9\r\n";
            File.WriteAllBytes(file, Encoding.Latin1.GetBytes(text));
            File.SetAttributes(file, FileAttributes.ReadOnly);

            SecurityCheck.Hosts(HostsFile.Read(file), lines => HostsFile.TurnOff(file, lines))[0].Fix!.Run();

            Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(text.Replace("  203.0.113.7", "# Turned off by KASPAR:   203.0.113.7"), Encoding.Latin1.GetString(File.ReadAllBytes(file)));
            Assert.DoesNotContain(HostsFile.Read(file), l => l.Names.Contains("bank.example.com"));
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
    }
}
