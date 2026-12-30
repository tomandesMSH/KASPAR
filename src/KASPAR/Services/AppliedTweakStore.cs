using System.Text.Json;
using System.Text.Json.Serialization;
using KASPAR.Models;
using KASPAR.Services.Tweaks;

namespace KASPAR.Services;

/// <summary>A tweak the user turned on that is no longer (fully) in place.</summary>
internal sealed record RevertedTweak(ScriptDefinition Script, string AppliedOnBuild);

/// <summary>Remembers which tweaks the user turned on, and on which Windows build, in a small JSON file.</summary>
internal sealed class AppliedTweakStore
{
    /// <summary>Not under LocalAppData\KASPAR: that is Velopack's install folder and is wiped on uninstall.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KASPAR", FileName(SignedInUser.Other?.Sid));

    /// <summary>One list per user, or tweaks of one would be reported as reverted to the next.</summary>
    internal static string FileName(string? otherUser) =>
        otherUser is null ? "applied-tweaks.json" : $"applied-tweaks-{otherUser}.json";

    private readonly string _path;
    private readonly Dictionary<string, string> _buildById;

    public AppliedTweakStore(string path)
    {
        _path = path;
        _buildById = Load(path);
    }

    public void Add(IEnumerable<string> ids, string build)
    {
        foreach (var id in ids)
        {
            _buildById[id] = build;
        }
        Save();
    }

    public void Remove(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            _buildById.Remove(id);
        }
        Save();
    }

    /// <summary>Remembered tweaks that are now Off or Partial. Unknown is not reported, since nothing proves a change.</summary>
    public IReadOnlyList<RevertedTweak> FindReverted(IEnumerable<ScriptDefinition> scripts, IRegistryReader reader) =>
        scripts.Where(s => _buildById.ContainsKey(s.Id) && s.GetState(reader) is TweakState.Off or TweakState.Partial)
            .Select(s => new RevertedTweak(s, _buildById[s.Id]))
            .ToList();

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), AppliedTweakJson.Default.DictionaryStringString) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return []; // missing or damaged: start over rather than block the app
        }
    }

    /// <summary>Writes a temp file first, so a crash cannot leave a half-written list behind.</summary>
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_buildById, AppliedTweakJson.Default.DictionaryStringString));
        File.Move(temp, _path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AppliedTweakJson : JsonSerializerContext;
