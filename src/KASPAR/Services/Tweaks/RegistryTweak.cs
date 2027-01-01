using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// One registry value a tweak owns. <see cref="RevertValue"/> is the Windows default, used on revert when the user's
/// earlier value is not known; null means "delete the value".
/// </summary>
internal sealed record RegValue(RegistryHive Hive, string Path, string Name, object Value, object? RevertValue)
{
    /// <summary>Overrides the exact comparison for values where only part of the data belongs to the tweak.</summary>
    public Func<object?, bool>? Matches { get; init; }

    /// <summary>Combines the current data (null when missing) with the value about to be written, for the same kind of values.</summary>
    public Func<object?, object, object>? Merge { get; init; }

    /// <summary>Identifies the value in <see cref="OriginalValueStore"/>.</summary>
    public string Id => $@"{Hive}\{Path}\{Name}";

    public bool IsApplied(IRegistryReader reader)
    {
        var actual = reader.ReadValue(Hive, Path, Name);
        return Matches?.Invoke(actual) ?? Value.Equals(actual);
    }

    public static RegValue Dword(RegistryHive hive, string path, string name, int value, int? revert) =>
        new(hive, path, name, value, revert);

    public static RegValue Str(RegistryHive hive, string path, string name, string value, string? revert) =>
        new(hive, path, name, value, revert);
}

/// <summary>One registry value of a tweak in words, for the user to read.</summary>
/// <param name="AfterRevert">What Revert leaves behind once the tweak has been turned on.</param>
internal sealed record RegistryChange(string Key, string Name, string Now, string WhenOn, string AfterRevert);

/// <summary>A tweak made of plain registry writes; replaces the old winreg-based Python scripts.</summary>
internal sealed class RegistryTweak(params RegValue[] values)
{
    /// <summary>Tells the running Windows about the change, for values it would otherwise read only at sign-in.</summary>
    public Action? Notify { get; init; }

    public void Apply()
    {
        Apply(new SystemRegistry(), OriginalValueStore.Default);
        Notify?.Invoke();
    }

    public void Revert()
    {
        Revert(new SystemRegistry(), OriginalValueStore.Default);
        Notify?.Invoke();
    }

    /// <summary>Whether a value from before the tweak is still saved, so it was turned on by KASPAR and not reverted since.</summary>
    public bool HasSaved(OriginalValueStore originals) => values.Any(v => originals.Find(v.Id) is not null);

    internal IReadOnlyList<RegValue> Values => values;

    public IEnumerable<string> ValueNames => values.Select(v => v.Name);

    /// <summary>Explains what the tweak does to this PC, without changing anything.</summary>
    public IReadOnlyList<RegistryChange> Describe(IRegistryReader reader, OriginalValueStore originals)
    {
        // Unlike in Apply, a value that cannot be read must not hide the others.
        var isOn = GetState(reader) == TweakState.On;
        return values.Select(v => Describe(v, reader, originals, isOn)).ToList();
    }

    private static RegistryChange Describe(RegValue v, IRegistryReader reader, OriginalValueStore originals, bool isOn)
    {
        var root = v.Hive == RegistryHive.LocalMachine ? "HKEY_LOCAL_MACHINE" : "HKEY_CURRENT_USER";
        var name = v.Name.Length == 0 ? "(Default)" : v.Name;
        object? now;
        bool applied;
        try
        {
            now = reader.ReadValue(v.Hive, v.Path, v.Name);
            applied = v.IsApplied(reader);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return new RegistryChange($@"{root}\{v.Path}", name, "cannot be read", Format(v.Value), "unknown");
        }

        var whenOn = applied ? now : v.Merge?.Invoke(now, v.Value) ?? v.Value;
        // What a later Revert finds: the value Apply is going to save, or the one it saved before.
        var saved = NeedsSaving(v, applied, isOn, originals) ? ToSaved(now) : originals.Find(v.Id);
        var afterRevert = v.Merge is not null ? v.Merge(now, v.RevertValue!)
            : saved is not null ? saved.Value
            : v.RevertValue;
        return new RegistryChange($@"{root}\{v.Path}", name, Format(now), Format(whenOn), Format(afterRevert));
    }

    private static string Format(object? value) => value switch
    {
        null => "not set",
        int number => number.ToString(),
        string text => $"\"{text}\"",
        _ => "other data",
    };

    internal void Apply(IRegistry registry, OriginalValueStore originals)
    {
        // Merged values need no entry: everything the user set in them survives both Apply and Revert.
        var isOn = values.All(v => v.IsApplied(registry));
        var toSave = values.Where(v => v.Merge is null && NeedsSaving(v, v.IsApplied(registry), isOn, originals))
            .ToDictionary(v => v.Id, v => ToSaved(registry.ReadValue(v.Hive, v.Path, v.Name)));
        var savedBefore = toSave.Keys.ToDictionary(id => id, originals.Find);
        var before = values.Select(v => registry.ReadValue(v.Hive, v.Path, v.Name)).ToList();
        originals.Save(toSave);

        var written = 0;
        try
        {
            foreach (var v in values)
            {
                Write(registry, v, v.Value);
                written++;
            }
        }
        catch (Exception)
        {
            // The user is told that the tweak failed, so none of it may stay.
            if (TryPutBack(registry, values.Take(written).Zip(before)))
            {
                TryForget(originals, savedBefore);
            }
            throw;
        }
    }

    /// <summary>False if a value could not be put back. What was saved for Revert is still needed then.</summary>
    private static bool TryPutBack(IRegistry registry, IEnumerable<(RegValue Value, object? Before)> written)
    {
        var complete = true;
        foreach (var (v, before) in written)
        {
            try
            {
                if (before is null)
                {
                    registry.DeleteValue(v.Hive, v.Path, v.Name);
                }
                else
                {
                    registry.WriteValue(v.Hive, v.Path, v.Name, before);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                complete = false;
            }
        }
        return complete;
    }

    private static void TryForget(OriginalValueStore originals, Dictionary<string, SavedValue?> savedBefore)
    {
        try
        {
            originals.Save(savedBefore);
        }
        catch (IOException)
        {
            // Harmless: the values are the ones in the registry now. The reason the tweak failed matters more.
        }
    }

    /// <summary>
    /// Whether Apply has to remember the current data of a value. One that is already applied says nothing about the time
    /// before if the whole tweak is on, or if there is an entry for it. Otherwise the user set it, for example dark apps
    /// but light Windows, and Revert must not take that away.
    /// </summary>
    private static bool NeedsSaving(RegValue v, bool applied, bool isOn, OriginalValueStore originals) =>
        !applied || (!isOn && originals.Find(v.Id) is null);

    internal void Revert(IRegistry registry, OriginalValueStore originals)
    {
        foreach (var v in values)
        {
            var saved = originals.Find(v.Id);
            if (saved is null && !v.IsApplied(registry))
            {
                continue; // Not from this tweak: the user's own choice, or the default already.
            }
            var target = saved is not null ? saved.Value : v.RevertValue;
            if (target is null)
            {
                registry.DeleteValue(v.Hive, v.Path, v.Name);
            }
            else
            {
                Write(registry, v, target);
            }
        }
        // Only now, so a revert that failed halfway can be repeated.
        originals.Remove(values.Select(v => v.Id));
    }

    /// <summary>Null for the registry types no tweak uses; Windows ignores such data here, so the default is as good.</summary>
    private static SavedValue? ToSaved(object? value) => value switch
    {
        null => new SavedValue(null, null),
        int number => new SavedValue(number, null),
        string text => new SavedValue(null, text),
        _ => null,
    };

    /// <summary>
    /// Compares the registry with the values <see cref="Apply"/> writes; type matters, so a "0" string is not a 0 DWORD.
    /// A missing or any other value counts as not applied. If anything is unreadable the result is Unknown.
    /// </summary>
    public TweakState GetState(IRegistryReader reader)
    {
        try
        {
            var applied = values.Count(v => v.IsApplied(reader));
            return applied == 0 ? TweakState.Off
                : applied == values.Length ? TweakState.On
                : TweakState.Partial;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return TweakState.Unknown;
        }
    }

    private static void Write(IRegistry registry, RegValue v, object value) =>
        registry.WriteValue(v.Hive, v.Path, v.Name,
            v.Merge?.Invoke(registry.ReadValue(v.Hive, v.Path, v.Name), value) ?? value);
}
