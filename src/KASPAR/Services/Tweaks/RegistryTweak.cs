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

/// <summary>A tweak made of plain registry writes; replaces the old winreg-based Python scripts.</summary>
internal sealed class RegistryTweak(params RegValue[] values)
{
    public void Apply() => Apply(new SystemRegistry(), OriginalValueStore.Default);

    public void Revert() => Revert(new SystemRegistry(), OriginalValueStore.Default);

    internal void Apply(IRegistry registry, OriginalValueStore originals)
    {
        // A value that is already applied says nothing about the time before, so an earlier entry for it is kept.
        // Merged values need no entry: everything the user set in them survives both Apply and Revert.
        originals.Save(values.Where(v => v.Merge is null && !v.IsApplied(registry))
            .ToDictionary(v => v.Id, v => ToSaved(registry.ReadValue(v.Hive, v.Path, v.Name))));

        foreach (var v in values)
        {
            Write(registry, v, v.Value);
        }
    }

    internal void Revert(IRegistry registry, OriginalValueStore originals)
    {
        foreach (var v in values)
        {
            var target = originals.Find(v.Id) is { } saved ? saved.Value : v.RevertValue;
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
