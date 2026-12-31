using System.Text.Json;
using System.Text.Json.Serialization;
using KASPAR.Models;
using KASPAR.Services.Tweaks;

namespace KASPAR.Services;

/// <summary>A tweak the user turned on that is no longer (fully) in place.</summary>
internal sealed record RevertedTweak(ScriptDefinition Script, string AppliedOnBuild);

/// <summary>Remembers which tweaks the user turned on, and on which Windows build, in a small JSON file.</summary>
/// <remarks>Everything but the constructor throws an <see cref="IOException"/> while the file cannot be read.</remarks>
internal sealed class AppliedTweakStore(string path)
{
    /// <summary>Not under LocalAppData\KASPAR: that is Velopack's install folder and is wiped on uninstall.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KASPAR", FileName(SignedInUser.Other?.Sid));

    /// <summary>One list per user, or tweaks of one would be reported as reverted to the next.</summary>
    internal static string FileName(string? otherUser) =>
        otherUser is null ? "applied-tweaks.json" : $"applied-tweaks-{otherUser}.json";

    private Dictionary<string, string>? _buildById;

    private Dictionary<string, string> BuildById => _buildById ??= Load();

    public void Add(IEnumerable<string> ids, string build)
    {
        foreach (var id in ids)
        {
            BuildById[id] = build;
        }
        Save();
    }

    public void Remove(IEnumerable<string> ids)
    {
        foreach (var id in ids)
        {
            BuildById.Remove(id);
        }
        Save();
    }

    /// <summary>Remembered tweaks that are now Off or Partial. Unknown is not reported, since nothing proves a change.</summary>
    public IReadOnlyList<RevertedTweak> FindReverted(IEnumerable<ScriptDefinition> scripts, IRegistryReader reader) =>
        scripts.Where(s => BuildById.ContainsKey(s.Id) && s.GetState(reader) is TweakState.Off or TweakState.Partial)
            .Select(s => new RevertedTweak(s, BuildById[s.Id]))
            .ToList();

    /// <summary>
    /// The tweaks KASPAR turned on that still have something to undo. Also those with a value saved for Revert: when a revert
    /// fails, the tweak is no longer remembered here, but the value is kept.
    /// </summary>
    public IReadOnlyList<ScriptDefinition> FindToUndo(
        IEnumerable<ScriptDefinition> scripts, IRegistryReader reader, OriginalValueStore originals) =>
        scripts.Where(s => s.Revert is not null && (s.HasSavedChange is { } hasSaved
                ? hasSaved(originals)
                : (BuildById.ContainsKey(s.Id) || s.RegistryValues?.HasSaved(originals) == true) && s.GetState(reader) != TweakState.Off))
            .ToList();

    private Dictionary<string, string> Load()
    {
        try
        {
            return SavedFile.Read(path) is { } json
                ? JsonSerializer.Deserialize(json, AppliedTweakJson.Default.DictionaryStringString) ?? []
                : [];
        }
        catch (JsonException)
        {
            return []; // damaged: start over rather than block the app
        }
    }

    /// <summary>Writes a temp file first, so a crash cannot leave a half-written list behind.</summary>
    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(BuildById, AppliedTweakJson.Default.DictionaryStringString));
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AppliedTweakJson : JsonSerializerContext;
