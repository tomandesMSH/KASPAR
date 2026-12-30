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
