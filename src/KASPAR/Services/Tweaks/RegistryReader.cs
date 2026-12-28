using Microsoft.Win32;

namespace KASPAR.Services.Tweaks;

/// <summary>Read-only registry access. State detection only ever gets this, so it cannot change anything.</summary>
public interface IRegistryReader
{
    /// <summary>The raw value, or null when the key or value does not exist. Throws when it cannot be read.</summary>
    object? ReadValue(RegistryHive hive, string path, string name);
}

/// <summary>Reads the real registry, through the same view <see cref="RegistryTweak"/> writes to.</summary>
internal sealed class SystemRegistryReader : IRegistryReader
{
    public object? ReadValue(RegistryHive hive, string path, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(path, writable: false);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }
}
