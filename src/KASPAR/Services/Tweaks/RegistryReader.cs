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
    /// <summary>The names of all values in a key; none when the key does not exist.</summary>
    IReadOnlyList<string> ValueNames(RegistryHive hive, string path);
    /// <summary>The names of the keys directly below a key; none when the key does not exist.</summary>
    IReadOnlyList<string> SubKeyNames(RegistryHive hive, string path);
    void WriteValue(RegistryHive hive, string path, string name, object value);
    /// <summary>Does nothing when the key or value does not exist.</summary>
    void DeleteValue(RegistryHive hive, string path, string name);
}

/// <summary>Reads the real registry, through the same view <see cref="SystemRegistry"/> writes to.</summary>
/// <param name="userKey">
/// The key in HKEY_USERS to use as HKEY_CURRENT_USER. Without it that is the one of the user who is signed in, even if
/// KASPAR runs as another account; see <see cref="SignedInUser"/>.
/// </param>
internal class SystemRegistryReader(string? userKey = null) : IRegistryReader
{
    protected RegistryKey Open(RegistryHive hive, bool writable)
    {
        if (hive != RegistryHive.CurrentUser || (userKey ?? SignedInUser.Other?.Sid) is not { } name)
        {
            return RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        }
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default);
        // Never fall back to HKEY_CURRENT_USER: that would change the settings of the wrong account.
        return users.OpenSubKey(name, writable) ?? throw new IOException("The settings of the signed-in user are not loaded.");
    }

    public object? ReadValue(RegistryHive hive, string path, string name)
    {
        using var baseKey = Open(hive, writable: false);
        using var key = baseKey.OpenSubKey(path, writable: false);
        return key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }
}

internal sealed class SystemRegistry(string? userKey = null) : SystemRegistryReader(userKey), IRegistry
{
    public IReadOnlyList<string> ValueNames(RegistryHive hive, string path)
    {
        using var baseKey = Open(hive, writable: false);
        using var key = baseKey.OpenSubKey(path, writable: false);
        return key?.GetValueNames() ?? [];
    }

    public IReadOnlyList<string> SubKeyNames(RegistryHive hive, string path)
    {
        using var baseKey = Open(hive, writable: false);
        using var key = baseKey.OpenSubKey(path, writable: false);
        return key?.GetSubKeyNames() ?? [];
    }

    public void WriteValue(RegistryHive hive, string path, string name, object value)
    {
        using var baseKey = Open(hive, writable: true);
        using var key = baseKey.CreateSubKey(path, writable: true);
        key.SetValue(name, value, value switch
        {
            int => RegistryValueKind.DWord,
            byte[] => RegistryValueKind.Binary,
            _ => RegistryValueKind.String,
        });
    }

    public void DeleteValue(RegistryHive hive, string path, string name)
    {
        using var baseKey = Open(hive, writable: true);
        using var key = baseKey.OpenSubKey(path, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    /// <summary>Does nothing when the key does not exist, and throws when it has subkeys.</summary>
    public void DeleteKey(RegistryHive hive, string path)
    {
        using var baseKey = Open(hive, writable: true);
        baseKey.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
