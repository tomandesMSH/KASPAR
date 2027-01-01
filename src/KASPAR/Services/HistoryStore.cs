using System.Text.Json;
using System.Text.Json.Serialization;
using KASPAR.Models;

namespace KASPAR.Services;

/// <param name="Name">The name shown at the time, so entries stay readable if a tweak is renamed or removed.</param>
internal sealed record HistoryEntry(DateTimeOffset Time, string Name, string Action, bool Success, string Message);

/// <summary>Remembers what KASPAR did on this PC and when, newest first.</summary>
internal sealed class HistoryStore(string path)
{
    public const int MaxEntries = 200;

    /// <summary>Next to the list of applied tweaks, for the same reason; see <see cref="AppliedTweakStore.DefaultPath"/>.</summary>
    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(AppliedTweakStore.DefaultPath)!, "history.json");

    private List<HistoryEntry>? _entries;
    /// <summary>False if there are entries that could not be read. They must not be replaced then.</summary>
    private bool _canSave = true;

    public IReadOnlyList<HistoryEntry> Entries => _entries ??= Load();

    public void Add(string name, string action, ScriptResult result)
    {
        _entries = Entries.Prepend(new HistoryEntry(DateTimeOffset.Now, name, action, result.Success, result.Message))
            .Take(MaxEntries).ToList();
        Save();
    }

    public void Clear()
    {
        _entries = [];
        _canSave = true;
        Save();
    }

    private List<HistoryEntry> Load()
    {
        try
        {
            if (SavedFile.Read(path) is not { } json)
            {
                return [];
            }
            var entries = JsonSerializer.Deserialize(json, HistoryJson.Default.ListHistoryEntry) ?? [];
            return entries.Where(e => e is { Name: not null, Action: not null, Message: not null }).ToList();
        }
        catch (JsonException)
        {
            return []; // damaged: start over rather than block the app
        }
        catch (IOException)
        {
            _canSave = false;
            return [];
        }
    }

    /// <summary>
    /// Writes a temp file first, so a crash cannot leave a half-written list behind. Never throws for a file problem:
    /// the tweak itself has already run, and the entry stays visible until KASPAR is closed.
    /// </summary>
    private void Save()
    {
        if (!_canSave)
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_entries!, HistoryJson.Default.ListHistoryEntry));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<HistoryEntry>))]
internal sealed partial class HistoryJson : JsonSerializerContext;
