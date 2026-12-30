using System.Text.Json;
using System.Text.Json.Serialization;

namespace KASPAR.Services;

/// <summary>Remembers how the user left the main page.</summary>
internal sealed class UiStateStore(string path)
{
    /// <summary>Next to the list of applied tweaks, for the same reason; see <see cref="AppliedTweakStore.DefaultPath"/>.</summary>
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(AppliedTweakStore.DefaultPath)!, "ui-state.json");

    /// <summary>Names of the open categories; null if nothing was saved yet.</summary>
    public IReadOnlyList<string>? LoadOpenCategories()
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), UiStateJson.Default.UiState)?.OpenCategories;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Never throws for a file problem: it only means that the page opens as it did before.</summary>
    public void SaveOpenCategories(IEnumerable<string> names)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new UiState(names.ToList()), UiStateJson.Default.UiState));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed record UiState(IReadOnlyList<string>? OpenCategories);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(UiState))]
internal sealed partial class UiStateJson : JsonSerializerContext;
