using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Tests;

/// <summary>In-memory registry; the tests never touch the real one.</summary>
internal sealed class FakeRegistry : IRegistry
{
    public Dictionary<(RegistryHive, string, string), object> Values { get; } = [];
    public Exception? Error { get; init; }
    /// <summary>Decides which keys Windows does not let KASPAR read.</summary>
    public Func<string, bool> Hides { get; set; } = _ => false;
    /// <summary>Decides which writes and deletes Windows refuses.</summary>
    public Func<string, object?, bool> Refuses { get; set; } = (_, _) => false;

    public object? ReadValue(RegistryHive hive, string path, string name) =>
        Error is not null ? throw Error : Hides(path) ? throw new UnauthorizedAccessException(path) : Values.GetValueOrDefault((hive, path, name));

    public IReadOnlyList<string> ValueNames(RegistryHive hive, string path) =>
        Values.Keys.Where(k => k.Item1 == hive && k.Item2 == path).Select(k => k.Item3).ToList();

    public IReadOnlyList<string> SubKeyNames(RegistryHive hive, string path) =>
        Values.Keys.Where(k => k.Item1 == hive && k.Item2.StartsWith(path + @"\"))
            .Select(k => k.Item2[(path.Length + 1)..].Split('\\')[0]).Distinct().ToList();

    public void WriteValue(RegistryHive hive, string path, string name, object value)
    {
        ThrowIfRefused(name, value);
        Values[(hive, path, name)] = value;
    }

    public void DeleteValue(RegistryHive hive, string path, string name)
    {
        ThrowIfRefused(name, null);
        Values.Remove((hive, path, name));
    }

    private void ThrowIfRefused(string name, object? value)
    {
        if (Refuses(name, value))
        {
            throw new UnauthorizedAccessException(name);
        }
    }
}
