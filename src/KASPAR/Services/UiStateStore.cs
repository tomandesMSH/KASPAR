using System.Text.Json;
using System.Text.Json.Serialization;

namespace KASPAR.Services;

/// <summary>Remembers how the user left the main page.</summary>
internal sealed class UiStateStore(string path)
{
    /// <summary>Next to the list of applied tweaks, for the same reason; see <see cref="AppliedTweakStore.DefaultPath"/>.</summary>
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(AppliedTweakStore.DefaultPath)!, "ui-state.json");

    /// <summary>Names of the open categories; null if nothing was saved yet.</summary>
    public IReadOnlyList<string>? LoadOpenCategories() => Load().OpenCategories;

    public void SaveOpenCategories(IEnumerable<string> names) => Save(Load() with { OpenCategories = names.ToList() });

    /// <summary>Ids of the pinned tweaks, in the order they were pinned.</summary>
    public IReadOnlyList<string> LoadPinned() => Load().Pinned ?? [];

    public void SavePinned(IEnumerable<string> ids) => Save(Load() with { Pinned = ids.ToList() });

    private UiState Load()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), UiStateJson.Default.UiState) ?? new UiState(null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new UiState(null, null);
        }
    }

    /// <summary>Never throws for a file problem: it only means that the page opens as it did before.</summary>
    private void Save(UiState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, UiStateJson.Default.UiState));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record UiState(IReadOnlyList<string>? OpenCategories, IReadOnlyList<string>? Pinned);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(UiState))]
internal sealed partial class UiStateJson : JsonSerializerContext;
