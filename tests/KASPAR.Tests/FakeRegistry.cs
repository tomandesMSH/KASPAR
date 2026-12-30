using KASPAR.Services.Tweaks;
using Microsoft.Win32;

namespace KASPAR.Tests;

/// <summary>In-memory registry; the tests never touch the real one.</summary>
internal sealed class FakeRegistry : IRegistry
{
    public Dictionary<(RegistryHive, string, string), object> Values { get; } = [];
    public Exception? Error { get; init; }

    public object? ReadValue(RegistryHive hive, string path, string name) =>
        Error is not null ? throw Error : Values.GetValueOrDefault((hive, path, name));

    public IReadOnlyList<string> ValueNames(RegistryHive hive, string path) =>
        Values.Keys.Where(k => k.Item1 == hive && k.Item2 == path).Select(k => k.Item3).ToList();

    public void WriteValue(RegistryHive hive, string path, string name, object value) => Values[(hive, path, name)] = value;

    public void DeleteValue(RegistryHive hive, string path, string name) => Values.Remove((hive, path, name));
}
