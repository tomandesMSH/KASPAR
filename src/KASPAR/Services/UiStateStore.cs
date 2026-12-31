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

    public void SaveOpenCategories(IEnumerable<string> names) => Save(s => s with { OpenCategories = names.ToList() });

    /// <summary>Ids of the pinned tweaks, in the order they were pinned.</summary>
    public IReadOnlyList<string> LoadPinned() => Load().Pinned ?? [];

    public void SavePinned(IEnumerable<string> ids) => Save(s => s with { Pinned = ids.ToList() });

    private UiState Load()
    {
        try
        {
            return Read();
        }
        catch (IOException)
        {
            return new UiState(null, null);
        }
    }

    /// <summary>Throws an <see cref="IOException"/> if there is a file that cannot be read right now.</summary>
    private UiState Read()
    {
        try
        {
            return (SavedFile.Read(path) is { } json ? JsonSerializer.Deserialize(json, UiStateJson.Default.UiState) : null)
                ?? new UiState(null, null);
        }
        catch (JsonException)
        {
            return new UiState(null, null);
        }
    }

    /// <summary>Never throws for a file problem: it only means that the page opens as it did before.</summary>
    private void Save(Func<UiState, UiState> change)
    {
        try
        {
            // Read again, so that saving one part cannot erase the other.
            var state = change(Read());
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
