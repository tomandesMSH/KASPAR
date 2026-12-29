using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>Read-only registry access. State detection only ever gets this, so it cannot change anything.</summary>
public interface IRegistryReader
{
    /// <summary>The raw value, or null when the key or value does not exist. Throws when it cannot be read.</summary>
    object? ReadValue(RegistryHive hive, string path, string name);
}

/// <summary>Registry access for applying and reverting tweaks.</summary>
internal interface IRegistry : IRegistryReader
{
    void WriteValue(RegistryHive hive, string path, string name, object value);
    /// <summary>Does nothing when the key or value does not exist.</summary>
    void DeleteValue(RegistryHive hive, string path, string name);
}

/// <summary>Reads the real registry, through the same view <see cref="SystemRegistry"/> writes to.</summary>
internal class SystemRegistryReader : IRegistryReader
{
    public object? ReadValue(RegistryHive hive, string path, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(path, writable: false);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }
}

internal sealed class SystemRegistry : SystemRegistryReader, IRegistry
{
    public void WriteValue(RegistryHive hive, string path, string name, object value)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.CreateSubKey(path, writable: true);
        key.SetValue(name, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
    }

    public void DeleteValue(RegistryHive hive, string path, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }
}
