using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>
/// One registry value a tweak owns. <see cref="RevertValue"/> of null means "delete the value on revert".
/// </summary>
internal sealed record RegValue(RegistryHive Hive, string Path, string Name, object Value, object? RevertValue)
{
    /// <summary>Overrides the exact comparison for values where only part of the data belongs to the tweak.</summary>
    public Func<object?, bool>? Matches { get; init; }

    /// <summary>Combines the current data (null when missing) with the value about to be written, for the same kind of values.</summary>
    public Func<object?, object, object>? Merge { get; init; }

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
    public void Apply()
    {
        foreach (var v in values)
        {
            Write(v, v.Value);
        }
    }

    public void Revert()
    {
        foreach (var v in values)
        {
            if (v.RevertValue is null)
            {
                DeleteValue(v);
            }
            else
            {
                Write(v, v.RevertValue);
            }
        }
    }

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

    private static void Write(RegValue v, object value)
    {
        using var baseKey = RegistryKey.OpenBaseKey(v.Hive, RegistryView.Default);
        using var key = baseKey.CreateSubKey(v.Path, writable: true);
        value = v.Merge?.Invoke(key.GetValue(v.Name), value) ?? value;
        key.SetValue(v.Name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
    }

    private static void DeleteValue(RegValue v)
    {
        using var baseKey = RegistryKey.OpenBaseKey(v.Hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(v.Path, writable: true);
        key?.DeleteValue(v.Name, throwOnMissingValue: false);
    }
}
