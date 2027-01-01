using System.Runtime.InteropServices;
using System.Text;

namespace KASPAR.Services.Tweaks;

internal enum BasePowerPlan
{
    PowerSaver,
    Balanced,
    HighPerformance,
    UltimatePerformance,
}

internal readonly record struct PowerPlanInfo(Guid Guid, string Name, bool IsActive);

/// <summary>
/// Manages Windows power plans via powrprof.dll (replaces PowerPlan.exe, which shelled out to powercfg.exe).
/// </summary>
internal static class PowerPlanManager
{
    private const uint AccessScheme = 16;
    private const uint ErrorNoMoreItems = 259;

    private static readonly Dictionary<BasePowerPlan, Guid> BaseSchemes = new()
    {
        [BasePowerPlan.PowerSaver] = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"),
        [BasePowerPlan.Balanced] = new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
        [BasePowerPlan.HighPerformance] = new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"),
        [BasePowerPlan.UltimatePerformance] = new Guid("e9a42b02-d5df-448d-aa00-03f14749eb61"),
    };

    /// <summary>The names Windows gives its own plans in English; a missing plan has no name to read.</summary>
    public static string NameOf(BasePowerPlan plan) => plan switch
    {
        BasePowerPlan.PowerSaver => "Power saver",
        BasePowerPlan.Balanced => "Balanced",
        BasePowerPlan.HighPerformance => "High performance",
        _ => "Ultimate Performance",
    };

    public static bool IsBuiltIn(Guid scheme) => BaseSchemes.ContainsValue(scheme);

    /// <summary>The plans of Windows itself that are not in the list, because they were deleted or never shown on this PC.</summary>
    public static IReadOnlyList<BasePowerPlan> Missing(IEnumerable<PowerPlanInfo> plans)
    {
        var present = plans.Select(p => p.Guid).ToHashSet();
        return BaseSchemes.Where(b => !present.Contains(b.Value)).Select(b => b.Key).ToList();
    }

    /// <summary>Brings a plan of Windows back with its original settings. The active plan stays the same.</summary>
    public static void Restore(BasePowerPlan plan)
    {
        using var schemePtr = new NativeGuid(BaseSchemes[plan]);
        var status = PowerRestoreIndividualDefaultPowerScheme(schemePtr.Pointer);
        if (status != 0)
        {
            throw new InvalidOperationException(status == 5
                ? "Access denied - run KASPAR as administrator."
                : $"Windows could not bring the plan back (error {status}).");
        }
        // Windows can report success for a plan this PC does not support.
        if (Missing(List()).Contains(plan))
        {
            throw new InvalidOperationException($"Windows does not offer {NameOf(plan)} on this PC.");
        }
    }

    // ─── Undo ───────────────────────────────────────────────────────────────

    private const string PlanBefore = @"PowerPlan\Before", PlanChosen = @"PowerPlan\Chosen", SavedDeleted = @"PowerPlan deleted\";

    public static void Switch(Guid scheme) => Switch(scheme, GetActiveScheme(), OriginalValueStore.Default, Activate);

    /// <summary>Makes a plan active and remembers the one that was before KASPAR.</summary>
    internal static void Switch(Guid scheme, Guid active, OriginalValueStore originals, Action<Guid> activate)
    {
        // A second switch must not replace what was there before the first one.
        var before = Before(active, originals) ?? active;
        var savedBefore = new[] { PlanBefore, PlanChosen }.ToDictionary(id => id, originals.Find);
        originals.Save(new Dictionary<string, SavedValue?>
        {
            [PlanBefore] = scheme == before ? null : new(null, before.ToString()),
            [PlanChosen] = scheme == before ? null : new(null, scheme.ToString()),
        });
        try
        {
            activate(scheme);
        }
        catch (Exception)
        {
            originals.TrySave(savedBefore);
            throw;
        }
    }

    /// <summary>The plan from before KASPAR, or null if KASPAR did not switch or the plan was switched elsewhere since.</summary>
    private static Guid? Before(Guid active, OriginalValueStore originals) =>
        originals.Find(PlanChosen)?.Text == active.ToString() && Guid.TryParse(originals.Find(PlanBefore)?.Text, out var before)
            ? before
            : null;

    /// <summary>The plan KASPAR switched to and the one from before. Null if that one cannot come back, because it was the user's own and is deleted.</summary>
    internal static (PowerPlanInfo Active, PowerPlanInfo Before)? Switched(
        OriginalValueStore originals, Func<IReadOnlyList<PowerPlanInfo>> list)
    {
        if (originals.Find(PlanChosen) is null)
        {
            return null;
        }
        var plans = list();
        foreach (var active in plans.Where(p => p.IsActive))
        {
            if (Before(active.Guid, originals) is not { } before)
            {
                continue;
            }
            foreach (var plan in plans.Where(p => p.Guid == before))
            {
                return (active, plan);
            }
            foreach (var (plan, guid) in BaseSchemes.Where(b => b.Value == before))
            {
                return (active, new PowerPlanInfo(guid, NameOf(plan), false));
            }
        }
        return null;
    }

    /// <summary>Goes back to the plan from before KASPAR, and brings it back first if it is a deleted one of Windows.</summary>
    internal static void SwitchBack(
        PowerPlanInfo active, PowerPlanInfo before, OriginalValueStore originals, Func<IReadOnlyList<PowerPlanInfo>> list,
        Action<Guid> activate, Action<BasePowerPlan> restore)
    {
        foreach (var plan in Missing(list()).Where(p => BaseSchemes[p] == before.Guid))
        {
            RestoreDeleted(plan, originals, list, restore);
        }
        Switch(before.Guid, active.Guid, originals, activate);
    }

    /// <summary>Deletes a plan. One of Windows is remembered, because it can be brought back; the user's own cannot.</summary>
    internal static void Delete(PowerPlanInfo plan, OriginalValueStore originals, Action<Guid> delete)
    {
        if (!IsBuiltIn(plan.Guid))
        {
            delete(plan.Guid);
            return;
        }
        var kind = BaseSchemes.Single(b => b.Value == plan.Guid).Key;
        SwitchMemory.Change(originals, SavedDeleted + kind, plan.Name, 1, 0, () => delete(plan.Guid));
    }

    /// <summary>The plans of Windows that were deleted with KASPAR and are still missing.</summary>
    internal static IReadOnlyList<(BasePowerPlan Plan, string Name)> Deleted(
        OriginalValueStore originals, Func<IReadOnlyList<PowerPlanInfo>> list)
    {
        var saved = SwitchMemory.Find(originals, SavedDeleted);
        return saved.Count == 0
            ? []
            : Missing(list()).Join(saved, p => p.ToString(), s => s.Key, (p, s) => (p, s.Name)).ToList();
    }

    /// <summary>Leaves a plan alone that is there again: restoring it would reset its settings.</summary>
    internal static void RestoreDeleted(
        BasePowerPlan plan, OriginalValueStore originals, Func<IReadOnlyList<PowerPlanInfo>> list, Action<BasePowerPlan> restore)
    {
        if (Missing(list()).Contains(plan))
        {
            restore(plan);
        }
        originals.Remove([SavedDeleted + plan]);
    }

    // ─── Windows ────────────────────────────────────────────────────────────

    public static IReadOnlyList<PowerPlanInfo> List()
    {
        var active = GetActiveScheme();
        var plans = new List<PowerPlanInfo>();
        var buffer = new byte[16];
        uint index = 0;

        while (true)
        {
            var bufferSize = (uint)buffer.Length;
            var status = PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, AccessScheme, index, buffer, ref bufferSize);
            if (status == ErrorNoMoreItems)
            {
                break;
            }
            if (status != 0)
            {
                throw new InvalidOperationException($"Could not enumerate power plans (error {status}).");
            }

            var guid = new Guid(buffer);
            plans.Add(new PowerPlanInfo(guid, ReadFriendlyName(guid), guid == active));
            index++;
        }

        return plans;
    }

    public static Guid GetActiveScheme()
    {
        var status = PowerGetActiveScheme(IntPtr.Zero, out var ptr);
        if (status != 0)
        {
            throw new InvalidOperationException($"Could not read the active power plan (error {status}).");
        }
        try
        {
            return Marshal.PtrToStructure<Guid>(ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>Duplicates a base scheme, renames the copy, and makes it active.</summary>
    public static Guid CreateFromBase(BasePowerPlan basePlan, string name)
    {
        using var basePtr = new NativeGuid(BaseSchemes[basePlan]);
        var dupStatus = PowerDuplicateScheme(IntPtr.Zero, basePtr.Pointer, out var newPtr);
        if (dupStatus != 0)
        {
            throw new InvalidOperationException($"Could not create the power plan (error {dupStatus}).");
        }

        Guid newGuid;
        try
        {
            newGuid = Marshal.PtrToStructure<Guid>(newPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(newPtr);
        }

        try
        {
            RenameAndActivate(newGuid, name);
        }
        catch (Exception)
        {
            // Otherwise every try would leave another copy of the base plan behind.
            using var unfinished = new NativeGuid(newGuid);
            PowerDeleteScheme(IntPtr.Zero, unfinished.Pointer);
            throw;
        }
        return newGuid;
    }

    private static void RenameAndActivate(Guid scheme, string name)
    {
        using var newPlanPtr = new NativeGuid(scheme);

        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        var renameStatus = PowerWriteFriendlyName(IntPtr.Zero, newPlanPtr.Pointer, IntPtr.Zero, IntPtr.Zero, nameBytes, (uint)nameBytes.Length);
        if (renameStatus != 0)
        {
            throw new InvalidOperationException($"Could not name the new power plan (error {renameStatus}).");
        }

        Switch(scheme);
    }

    public static void Activate(Guid scheme)
    {
        using var schemePtr = new NativeGuid(scheme);
        var status = PowerSetActiveScheme(IntPtr.Zero, schemePtr.Pointer);
        if (status != 0)
        {
            throw new InvalidOperationException($"Could not switch the power plan (error {status}).");
        }
    }

    /// <summary>Deletes a power plan. Windows refuses to delete the currently active plan.</summary>
    public static void Delete(Guid scheme)
    {
        using var schemePtr = new NativeGuid(scheme);
        var status = PowerDeleteScheme(IntPtr.Zero, schemePtr.Pointer);
        if (status != 0)
        {
            throw new InvalidOperationException(status == 5
                ? "Access denied - run KASPAR as administrator."
                : $"Could not delete the power plan (error {status}). It may be the active plan - switch to another plan first.");
        }
    }

    private static string ReadFriendlyName(Guid scheme)
    {
        using var schemePtr = new NativeGuid(scheme);
        uint size = 0;
        PowerReadFriendlyName(IntPtr.Zero, schemePtr.Pointer, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if (size == 0)
        {
            return scheme.ToString();
        }

        var buffer = new byte[size];
        var status = PowerReadFriendlyName(IntPtr.Zero, schemePtr.Pointer, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
        if (status != 0)
        {
            return scheme.ToString();
        }

        return Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    /// <summary>Unmanaged copy of a <see cref="Guid"/>, for the raw GUID* parameters powrprof.dll expects.</summary>
    private readonly struct NativeGuid : IDisposable
    {
        public IntPtr Pointer { get; }

        public NativeGuid(Guid guid)
        {
            Pointer = Marshal.AllocHGlobal(16);
            Marshal.Copy(guid.ToByteArray(), 0, Pointer, 16);
        }

        public void Dispose() => Marshal.FreeHGlobal(Pointer);
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(IntPtr RootPowerKey, IntPtr SchemeGuid, IntPtr SubGroupOfPowerSettingsGuid, uint AccessFlags, uint Index, byte[] Buffer, ref uint BufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr RootPowerKey, IntPtr SchemeGuid, IntPtr SubGroupOfPowerSettingsGuid, IntPtr PowerSettingGuid, byte[]? Buffer, ref uint BufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr UserRootPowerKey, out IntPtr ActivePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr UserRootPowerKey, IntPtr SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerDuplicateScheme(IntPtr RootPowerKey, IntPtr SourceSchemeGuid, out IntPtr DestinationSchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteFriendlyName(IntPtr RootPowerKey, IntPtr SchemeGuid, IntPtr SubGroupOfPowerSettingsGuid, IntPtr PowerSettingGuid, byte[] Buffer, uint BufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerRestoreIndividualDefaultPowerScheme(IntPtr SchemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerDeleteScheme(IntPtr RootPowerKey, IntPtr SchemeGuid);
}
