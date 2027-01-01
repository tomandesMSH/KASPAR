using System.Diagnostics;
using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

/// <summary>
/// Runs the real tweaks against the real Windows. They change this PC and need administrator rights, so they are
/// skipped unless KASPAR_SYSTEM_TESTS is 1. The build workflow sets it on its throwaway machine.
/// </summary>
[Trait("Category", "System")]
[Collection(ChangesWindows.Name)]
public sealed class SystemTests : IDisposable
{
    private const string DataCollection = @"Software\Policies\Microsoft\Windows\DataCollection";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private readonly SystemRegistry _registry = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    /// <summary>All tweaks whose state can be read back, so a new one is covered as soon as it is in the catalog.</summary>
    public static TheoryData<string> DetectableTweaks =>
        new(ScriptCatalog.Categories.SelectMany(c => c.Scripts).Where(s => s.Detect is not null).Select(s => s.Id));

    [SystemTheory]
    [MemberData(nameof(DetectableTweaks))]
    public void Tweak_is_on_after_apply_and_as_before_after_revert(string id)
    {
        var tweak = ScriptCatalog.Categories.SelectMany(c => c.Scripts).Single(s => s.Id == id);

        // Windows may come with some of a tweak's values, and Revert goes back to exactly that.
        var expected = tweak.GetState(_registry) == TweakState.Partial ? TweakState.Partial : TweakState.Off;

        tweak.Apply!();
        Assert.Equal(TweakState.On, tweak.GetState(_registry));

        tweak.Revert!();
        Assert.Equal(expected, tweak.GetState(_registry));
    }

    /// <summary>Another account is a second key in HKEY_USERS, so an extra one stands in for it here.</summary>
    [SystemFact]
    public void Tweaks_for_another_user_leave_this_account_alone()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "user.hiv");
        var name = "KASPAR_" + Guid.NewGuid().ToString("N");
        // Any small key will do as the start of the other user's settings.
        Assert.Equal(0, SystemCommand.Run("reg.exe", $@"save HKCU\Environment ""{file}""", TimeSpan.FromMinutes(1)));
        Assert.Equal(0, SystemCommand.Run("reg.exe", $@"load HKU\{name} ""{file}""", TimeSpan.FromMinutes(1)));
        try
        {
            var other = new SystemRegistry(name);
            var originals = new OriginalValueStore(Path.Combine(_dir, "original.json"), () => name);
            foreach (var tweak in ScriptCatalog.Categories.SelectMany(c => c.Scripts).Select(s => s.RegistryValues).OfType<RegistryTweak>())
            {
                var mine = MyValues(tweak);

                tweak.Apply(other, originals);
                Assert.Equal(TweakState.On, tweak.GetState(other));
                Assert.Equal(mine, MyValues(tweak));

                tweak.Revert(other, originals);
                Assert.NotEqual(TweakState.On, tweak.GetState(other));
                Assert.Equal(mine, MyValues(tweak));
            }
        }
        finally
        {
            // Fails while a handle to the key is open, so this also finds one that is not closed.
            Assert.Equal(0, SystemCommand.Run("reg.exe", $@"unload HKU\{name}", TimeSpan.FromMinutes(1)));
        }
    }

    private List<(string Key, string Name, string Now)> MyValues(RegistryTweak tweak) =>
        tweak.Describe(_registry, new OriginalValueStore(Path.Combine(_dir, "none.json")))
            .Where(c => c.Key.StartsWith("HKEY_CURRENT_USER")).Select(c => (c.Key, c.Name, c.Now)).ToList();

    [SystemFact]
    public void A_user_is_reached_through_HKEY_USERS()
    {
        using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
        var bySid = new SystemRegistry(self.User!.Value);
        // Classes is a link to another file, and the classic right-click menu is stored there.
        foreach (var path in new[] { @"Software\KASPAR test", @"Software\Classes\KASPAR.Test" })
        {
            try
            {
                bySid.WriteValue(RegistryHive.CurrentUser, path, "a", 1);
                using (var key = Registry.CurrentUser.OpenSubKey(path))
                {
                    Assert.Equal(1, key?.GetValue("a"));
                }
                Assert.Equal(["a"], bySid.ValueNames(RegistryHive.CurrentUser, path));
            }
            finally
            {
                bySid.DeleteKey(RegistryHive.CurrentUser, path);
            }
            using var gone = Registry.CurrentUser.OpenSubKey(path);
            Assert.Null(gone);
        }
    }

    [SystemFact]
    public void The_settings_of_a_missing_user_are_an_error()
    {
        var nobody = new SystemRegistry("S-1-5-21-1-2-3-4");
        Assert.Throws<IOException>(() => nobody.WriteValue(RegistryHive.CurrentUser, @"Software\KASPAR test", "a", 1));
        Assert.Equal(TweakState.Unknown, TweakLibrary.StartAds.GetState(nobody));
    }

    [SystemFact]
    public void Nobody_else_is_signed_in_here() => Assert.Null(SignedInUser.Other);

    [SystemFact]
    public void Revert_restores_the_users_own_policy()
    {
        var originals = new OriginalValueStore(Path.Combine(_dir, "original.json"));
        var before = _registry.ReadValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry");
        try
        {
            _registry.WriteValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry", 1);

            TweakLibrary.AdvertisementId.Apply(_registry, originals);
            Assert.Equal(0, _registry.ReadValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry"));

            TweakLibrary.AdvertisementId.Revert(_registry, originals);
            Assert.Equal(1, _registry.ReadValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry"));
        }
        finally
        {
            if (before is null)
            {
                _registry.DeleteValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry");
            }
            else
            {
                _registry.WriteValue(RegistryHive.LocalMachine, DataCollection, "AllowTelemetry", before);
            }
        }
    }

    [SystemTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Local_account_is_created_in_the_right_groups(bool asAdmin)
    {
        var name = "kaspar" + Guid.NewGuid().ToString("N")[..8];
        var password = $"Aa1!{Guid.NewGuid():N}";
        LocalAccountManager.Create(name, password, asAdmin);
        try
        {
            // S-1-5-32-545 is Users and 544 is Administrators, whatever the language of Windows.
            Assert.Contains(name, GroupMembers("S-1-5-32-545"));
            Assert.Equal(asAdmin, GroupMembers("S-1-5-32-544").Contains(name));
            Assert.Equal("never", RunPowerShell($"if ((Get-LocalUser {name}).PasswordExpires) {{ 'expires' }} else {{ 'never' }}").Trim());

            var error = Assert.Throws<InvalidOperationException>(() => LocalAccountManager.Create(name, password, asAdmin));
            Assert.Contains("already exists", error.Message);
        }
        finally
        {
            RunPowerShell($"Remove-LocalUser -Name {name}");
        }
    }

    [SystemFact]
    public void Power_plan_can_be_created_switched_and_deleted()
    {
        var before = PowerPlanManager.GetActiveScheme();
        var created = PowerPlanManager.CreateFromBase(BasePowerPlan.Balanced, "KASPAR Tëst");
        try
        {
            Assert.Contains(new PowerPlanInfo(created, "KASPAR Tëst", IsActive: true), PowerPlanManager.List());
        }
        finally
        {
            PowerPlanManager.Activate(before);
            PowerPlanManager.Delete(created);
        }
        Assert.Equal(before, PowerPlanManager.GetActiveScheme());
        Assert.DoesNotContain(PowerPlanManager.List(), p => p.Guid == created);
    }

    [SystemFact]
    public void Deleted_power_plan_of_Windows_can_be_brought_back()
    {
        var plan = PowerPlanManager.List().FirstOrDefault(p => !p.IsActive && PowerPlanManager.IsBuiltIn(p.Guid));
        if (plan.Guid == Guid.Empty)
        {
            return; // this PC only has the active one
        }
        var before = PowerPlanManager.Missing(PowerPlanManager.List());

        PowerPlanManager.Delete(plan.Guid);
        var deleted = Assert.Single(PowerPlanManager.Missing(PowerPlanManager.List()).Except(before));

        PowerPlanManager.Restore(deleted);
        Assert.Contains(PowerPlanManager.List(), p => p.Guid == plan.Guid && !p.IsActive);
        Assert.Equal(before, PowerPlanManager.Missing(PowerPlanManager.List()));
    }

    [SystemFact]
    public async Task Installed_apps_can_be_listed()
    {
        var apps = await AppPackages.ListAsync();
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        Assert.DoesNotContain(apps, a => a.IsSystem || a.Id == "Microsoft.WindowsStore");
    }

    /// <summary>Installs an old version of the same program as the test below, so there is something to update.</summary>
    [SystemFact]
    public void Winget_finds_an_update_and_installs_it()
    {
        if (AppPackages.InstallFolder("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe") is null)
        {
            return;
        }
        var tool = Winget.FindTool();
        int Run(string arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(5));
        try
        {
            Assert.Equal(0, Run("install --id jqlang.jq --exact --version 1.7.1 --silent --accept-package-agreements --accept-source-agreements"));

            var update = Assert.Single(Winget.FindUpdates(), u => u.Program.Id == "jqlang.jq");
            Assert.Equal(("1.7.1", true), (update.Installed, update.Suggested));
            Assert.NotEqual(update.Installed, update.Available);
            Assert.NotEmpty(update.Name);

            Assert.False(Winget.Update(update));
            Assert.DoesNotContain(Winget.FindUpdates(), u => u.Program.Id == "jqlang.jq");
        }
        finally
        {
            Run("uninstall --id jqlang.jq --exact --silent --accept-source-agreements");
        }
    }

    /// <summary>Downloads a program of 1 MB and removes it again.</summary>
    [SystemFact]
    public void Winget_lists_programs_and_installs_one()
    {
        if (AppPackages.InstallFolder("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe") is null)
        {
            return; // Not every Windows has winget. The UI check prints whether the build machine does.
        }
        Directory.CreateDirectory(_dir);
        var tool = Winget.FindTool();
        int Run(string file, string arguments) => SystemCommand.Run(file, arguments, TimeSpan.FromMinutes(5));

        Winget.Export(Path.Combine(_dir, "winget.json"), tool, Run);
        Assert.True(File.Exists(Path.Combine(_dir, "winget.json")));

        var program = new WingetProgram("jqlang.jq", "winget");
        try
        {
            Assert.EndsWith("1 program(s) installed", Winget.Install([program], tool, Run, _ => { }).Message);
            Assert.Equal("0 program(s) installed, 1 already there", Winget.Install([program], tool, Run, _ => { }).Message);
        }
        finally
        {
            Run(tool, $"uninstall --id {program.Id} --exact --silent --accept-source-agreements");
        }
    }

    [SystemTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_app_can_be_removed_for_everyone_or_for_one_user(bool forEveryone)
    {
        const string unlock = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";
        const string allow = "AllowDevelopmentWithoutDevLicense";
        var before = _registry.ReadValue(RegistryHive.LocalMachine, unlock, allow);
        // Not in _dir: Windows may keep the folder of a removed app open for a moment.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "kaspar-test-app");
        Directory.CreateDirectory(folder);
        File.Copy(SystemCommand.PathOf("where.exe"), Path.Combine(folder, "app.exe"), overwrite: true);
        // Any picture will do as the logo; this one is a single pixel.
        File.WriteAllBytes(Path.Combine(folder, "logo.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        var manifest = Path.Combine(folder, "AppxManifest.xml");
        File.WriteAllText(manifest, """
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                     xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                     xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
                     IgnorableNamespaces="uap rescap">
              <Identity Name="KASPAR.SystemTest" Publisher="CN=KASPAR" Version="1.0.0.0" ProcessorArchitecture="x64" />
              <Properties>
                <DisplayName>KASPAR system test app</DisplayName>
                <PublisherDisplayName>KASPAR</PublisherDisplayName>
                <Logo>logo.png</Logo>
              </Properties>
              <Dependencies>
                <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.26100.0" />
              </Dependencies>
              <Resources><Resource Language="en-us" /></Resources>
              <Applications>
                <Application Id="App" Executable="app.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap:VisualElements DisplayName="KASPAR system test app" Description="KASPAR" BackgroundColor="transparent"
                                      Square150x150Logo="logo.png" Square44x44Logo="logo.png" />
                </Application>
              </Applications>
              <Capabilities><rescap:Capability Name="runFullTrust" /></Capabilities>
            </Package>
            """);
        try
        {
            _registry.WriteValue(RegistryHive.LocalMachine, unlock, allow, 1);
            RunPowerShell($"$ErrorActionPreference = 'Stop'; Add-AppxPackage -Register '{manifest}'");
            var app = Assert.Single(await AppPackages.ListAsync(), a => a.Id == "KASPAR.SystemTest");

            if (forEveryone)
            {
                await AppPackages.RemoveForEveryoneAsync(app);
            }
            else
            {
                using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
                AppPackages.RemoveForUser(app, self.User!.Value);
            }
            Assert.Null(AppPackages.FindByFamily(app.Family));
        }
        finally
        {
            RunPowerShell("Get-AppxPackage KASPAR.SystemTest | Remove-AppxPackage");
            if (before is null)
            {
                _registry.DeleteValue(RegistryHive.LocalMachine, unlock, allow);
            }
            else
            {
                _registry.WriteValue(RegistryHive.LocalMachine, unlock, allow, before);
            }
        }
    }

    [SystemFact]
    public void The_camera_can_be_turned_off_for_desktop_programs()
    {
        const string key = AppPermissions.ConsentStore + @"\webcam\NonPackaged";
        PermissionSwitch Desktop() => AppPermissions.List()[0].DesktopPrograms!;
        var before = _registry.ReadValue(RegistryHive.CurrentUser, key, "Value");
        try
        {
            AppPermissions.SetAllowed(Desktop(), "Camera for desktop programs", allowed: false);
            Assert.False(Desktop().Allowed);
            AppPermissions.SetAllowed(Desktop(), "Camera for desktop programs", allowed: true);
            Assert.True(Desktop().Allowed);
        }
        finally
        {
            if (before is null)
            {
                _registry.DeleteValue(RegistryHive.CurrentUser, key, "Value");
            }
            else
            {
                _registry.WriteValue(RegistryHive.CurrentUser, key, "Value", before);
            }
        }
    }

    [SystemFact]
    public void Drivers_can_be_saved_and_added_again()
    {
        PcBackup.Runner run = (tool, arguments) => SystemCommand.Run(tool, arguments, TimeSpan.FromMinutes(10));
        PcBackup.SaveDrivers(_dir, run);
        if (PcBackup.Find(_dir) is null)
        {
            return; // this PC only uses drivers that come with Windows
        }
        // They are all installed already, so this changes nothing.
        PcBackup.RestoreDrivers(_dir, run);
    }

    [SystemFact]
    public void Links_and_compressed_files_do_not_count_as_more_than_they_take()
    {
        const int size = 4 * 1024 * 1024;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        var looked = Directory.CreateDirectory(Path.Combine(_dir, "looked")).FullName;
        File.WriteAllBytes(Path.Combine(elsewhere, "linked.bin"), new byte[size]);
        File.WriteAllBytes(Path.Combine(looked, "normal.bin"), new byte[size]);
        var link = Path.Combine(looked, "link");
        SystemCommand.Run("cmd.exe", $"/c mklink /J \"{link}\" \"{elsewhere}\"", TimeSpan.FromMinutes(1));
        try
        {
            Assert.True(File.Exists(Path.Combine(link, "linked.bin")), "The link was not made.");
            Assert.Equal(size, SpaceUsage.Scan(looked).Size);
        }
        finally
        {
            // Deleting the whole folder at the end fails if it has such a link in it.
            Directory.Delete(link);
        }

        var zeros = Path.Combine(looked, "zeros.bin");
        File.WriteAllBytes(zeros, new byte[size]);
        SystemCommand.Run("compact.exe", $"/c \"{zeros}\"", TimeSpan.FromMinutes(1));
        Assert.True(File.GetAttributes(zeros).HasFlag(FileAttributes.Compressed), "The file was not compressed.");
        Assert.InRange(SpaceUsage.Scan(looked).Size, size, size + size / 2);
    }

    [SystemFact]
    public void The_drives_can_be_read()
    {
        var report = Drives.Read();

        Assert.NotNull(report.Disks);
        var windows = Assert.Single(report.Disks, d => d.Letters?.Contains(Environment.SystemDirectory[0]) == true);
        Assert.True(windows.Size > 0);
        Assert.NotEqual("", windows.Details);
        Assert.NotNull(windows.Health);
        // Windows Server only has BitLocker if somebody added it.
        if (report.Volumes is { } volumes)
        {
            Assert.All(volumes, v => Assert.NotNull(v.Protection));
        }
    }

    [SystemFact]
    public void A_program_that_crashed_is_in_the_crash_history()
    {
        // Ends PowerShell the way a real crash does.
        SystemCommand.Run(@"WindowsPowerShell\v1.0\powershell.exe",
            "-NoProfile -Command [Environment]::FailFast('KASPAR test')", TimeSpan.FromMinutes(1));

        // Windows writes it down a moment later.
        CrashEntry? crash = null;
        for (var second = 0; second < 60 && crash is null; second++)
        {
            Thread.Sleep(1000);
            crash = CrashHistory.Read().Programs.FirstOrDefault(p => p.Title.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase));
        }

        Assert.NotNull(crash);
        Assert.StartsWith("Crashed", crash.Happened);
        Assert.InRange(crash.Last, DateTime.Now.AddMinutes(-10), DateTime.Now.AddMinutes(1));
    }

    [SystemFact]
    public void A_program_that_keeps_the_PC_awake_is_found()
    {
        const uint untilChanged = 0x80000000, system = 1, screen = 2;
        var self = Path.GetFileName(Environment.ProcessPath);
        SleepBlocker? Find() => SleepWake.Blockers().SingleOrDefault(b => b.Name.Equals(self, StringComparison.OrdinalIgnoreCase));

        Assert.Null(Find());
        try
        {
            Assert.NotEqual(0u, SetThreadExecutionState(untilChanged | system));
            Assert.False(Assert.IsType<SleepBlocker>(Find()).KeepsScreenOn);
            Assert.NotEqual(0u, SetThreadExecutionState(untilChanged | system | screen));
            Assert.True(Assert.IsType<SleepBlocker>(Find()).KeepsScreenOn);
        }
        finally
        {
            SetThreadExecutionState(untilChanged);
        }
        Assert.Null(Find());
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint state);

    [SystemFact]
    public void Wake_timers_can_be_turned_off_and_on()
    {
        static uint PluggedIn()
        {
            var (_, output) = SystemCommand.Read("powercfg.exe", "/qh SCHEME_CURRENT SUB_SLEEP RTCWAKE", TimeSpan.FromMinutes(1));
            var match = System.Text.RegularExpressions.Regex.Match(output, "Current AC Power Setting Index: 0x([0-9a-f]+)");
            Assert.True(match.Success, output);
            return Convert.ToUInt32(match.Groups[1].Value, 16);
        }

        var before = SleepWake.Timers();
        Assert.Equal(PluggedIn(), before.PluggedIn);
        try
        {
            SleepWake.SetTimers(false);
            Assert.False(SleepWake.Timers().IsOn);
            Assert.Equal(0u, PluggedIn());

            SleepWake.SetTimers(true);
            Assert.True(SleepWake.Timers().IsOn);
            Assert.Equal(PluggedIn(), SleepWake.Timers().PluggedIn);
        }
        finally
        {
            SleepWake.SetTimers(before);
        }
    }

    [SystemFact]
    public void Devices_that_may_wake_the_PC_are_the_ones_powercfg_lists()
    {
        static IEnumerable<string> Ask(string query) =>
            SystemCommand.Read("powercfg.exe", $"/devicequery {query}", TimeSpan.FromMinutes(1)).Output
                .Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l != "NONE").Order(StringComparer.Ordinal);

        var devices = SleepWake.Devices();
        Assert.Equal(Ask("wake_armed"), devices.Where(d => d.CanWake).Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Ask("wake_programmable").Union(Ask("wake_armed")).Order(StringComparer.Ordinal),
            devices.Select(d => d.Name).Order(StringComparer.Ordinal));

        // A virtual machine may have none.
        if (devices.FirstOrDefault() is { } device)
        {
            SleepWake.SetDevice(device.Name, !device.CanWake);
            SleepWake.SetDevice(device.Name, device.CanWake);
        }
    }

    [SystemFact]
    public void Batteries_and_wakes_can_be_read()
    {
        // The machine of the build has no battery and never sleeps, so this only shows that Windows accepts the questions.
        Assert.All(Batteries.List(), b => Assert.NotEmpty(b.Condition));
        Assert.All(SleepWake.Causes(), c => Assert.NotEmpty(c.Title));
    }

    private SecurityFinding Finding(string name) => SecurityCheck.Read().SelectMany(p => p.Findings).First(f => f.Name == name);

    [SystemFact]
    public void An_exclusion_from_the_virus_scan_is_found_and_removed()
    {
        // The name tries to be a command.
        var folder = @"C:\KASPAR check $(1+1) 'quoted' ’; exit 7 #";
        var add = SecurityCheck.RemoveExclusionArguments("ExclusionPath", folder).Split(' ');
        var script = System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(add[^1])).Replace("Remove-MpPreference", "Add-MpPreference");
        add[^1] = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        var (code, output) = SystemCommand.Read(@"WindowsPowerShell\v1.0\powershell.exe", string.Join(' ', add), TimeSpan.FromMinutes(2));
        Assert.True(code == 0, $"Windows did not add the exclusion (code {code}): {output}");

        var fix = Finding(folder).Fix;
        Assert.NotNull(fix);
        Assert.True(fix.IsOn);
        fix.Run();
        Assert.DoesNotContain(SecurityCheck.Read().SelectMany(p => p.Findings), f => f.Name == folder);
    }

    [SystemFact]
    public void The_firewall_can_be_turned_on_again()
    {
        static void Set(string state) =>
            Assert.Equal(0, SystemCommand.Run("netsh.exe", $"advfirewall set allprofiles state {state}", TimeSpan.FromMinutes(1)));
        try
        {
            Set("off");
            var off = Finding("Firewall");
            Assert.Equal(SecurityLevel.Problem, off.Level);
            Assert.NotNull(off.Fix);
            off.Fix.Run();
            Assert.Equal(SecurityLevel.Good, Finding("Firewall").Level);
        }
        finally
        {
            Set("on");
        }
    }

    [SystemFact]
    public void A_replaced_program_and_a_blocked_tool_are_found_and_put_back()
    {
        const string program = "kaspar-check.exe", blocked = "Registry Editor is blocked";
        // Nothing may look replaced on a PC where nothing is.
        Assert.Equal(SecurityLevel.Good, Finding("Start of the desktop").Level);
        try
        {
            _registry.WriteValue(RegistryHive.LocalMachine, $@"{SecurityCheck.ProgramOptions}\{program}", "Debugger", "cmd.exe");
            _registry.WriteValue(RegistryHive.CurrentUser, SecurityCheck.AccountControl, "DisableRegistryTools", 1);
            Finding(program).Fix!.Run();
            Finding(blocked).Fix!.Run();
            Assert.DoesNotContain(SecurityCheck.Read().SelectMany(p => p.Findings), f => f.Name is program or blocked);
        }
        finally
        {
            _registry.DeleteValue(RegistryHive.CurrentUser, SecurityCheck.AccountControl, "DisableRegistryTools");
            _registry.DeleteKey(RegistryHive.LocalMachine, $@"{SecurityCheck.ProgramOptions}\{program}");
        }
    }

    [SystemFact]
    public void The_security_of_this_PC_can_be_checked() =>
        Assert.DoesNotContain(SecurityCheck.Read().SelectMany(p => p.Findings), f => f.Detail.StartsWith("Could not be checked"));

    [SystemFact]
    public void Installed_programs_can_be_listed() => Assert.NotEmpty(PcBackup.Programs(_registry));

    [SystemFact]
    public void Shutdown_flyout_mode_can_be_read_back()
    {
        var before = ShutdownFlyout.Current();
        try
        {
            Assert.All(Enum.GetValues<ShutdownFlyoutMode>(), mode =>
            {
                ShutdownFlyout.Set(mode);
                Assert.Equal(mode, ShutdownFlyout.Current());
            });
        }
        finally
        {
            ShutdownFlyout.Set(before ?? ShutdownFlyoutMode.UpdatesForced);
        }
    }

    private static string[] GroupMembers(string sid) =>
        RunPowerShell($"Get-LocalGroupMember -SID {sid} | ForEach-Object {{ $_.Name.Split('\\')[-1] }}")
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static string RunPowerShell(string command)
    {
        var info = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", command])
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        // Set by PowerShell 7, which the workflow runs in; Windows PowerShell would then load the wrong modules.
        info.Environment.Remove("PSModulePath");
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
        return output;
    }
}

/// <summary>
/// The classes that install, stop or repair parts of Windows. Together in one collection, because xUnit runs others at the
/// same time, and DISM may wait forever if a test stops Windows Update in between.
/// </summary>
internal static class ChangesWindows
{
    public const string Name = "Changes Windows";
}

internal static class SystemTestSwitch
{
    public static string? SkipReason => Environment.GetEnvironmentVariable("KASPAR_SYSTEM_TESTS") == "1"
        ? null
        : "Changes this PC; set KASPAR_SYSTEM_TESTS=1 to run it.";
}

public sealed class SystemFactAttribute : FactAttribute
{
    public SystemFactAttribute() => Skip = SystemTestSwitch.SkipReason;
}

public sealed class SystemTheoryAttribute : TheoryAttribute
{
    public SystemTheoryAttribute() => Skip = SystemTestSwitch.SkipReason;
}
