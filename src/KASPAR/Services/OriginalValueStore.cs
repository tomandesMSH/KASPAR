using System.Text.Json;
using System.Text.Json.Serialization;

namespace KASPAR.Services;

/// <summary>What a setting held before a tweak changed it. Both null means it did not exist.</summary>
internal sealed record SavedValue(int? Number, string? Text)
{
    [JsonIgnore]
    public object? Value => Number is { } number ? number : Text;
}

/// <summary>Remembers the user's own settings from before a tweak overwrote them, so Revert can put them back.</summary>
/// <param name="otherUser">The SID of the user whose settings are changed if that is not the account KASPAR runs as.</param>
internal sealed class OriginalValueStore(string path, Func<string?>? otherUser = null)
{
    /// <summary>Next to the list of applied tweaks, for the same reason; see <see cref="AppliedTweakStore.DefaultPath"/>.</summary>
    public static OriginalValueStore Default { get; } =
        new(Path.Combine(Path.GetDirectoryName(AppliedTweakStore.DefaultPath)!, "original-values.json"), () => SignedInUser.Other?.Sid);

    /// <summary>
    /// Several users may borrow the same administrator, and all of them share this file. Their own settings are kept
    /// apart; those of the PC are the same for everybody.
    /// </summary>
    private string Key(string id) =>
        (id.StartsWith(@"CurrentUser\", StringComparison.Ordinal) || id.StartsWith(@"DeviceSetupRegion\", StringComparison.Ordinal))
        && otherUser?.Invoke() is { } sid
            ? $@"{sid}\{id}"
            : id;

    // A revert that timed out in the UI may still be running while the next tweak starts.
    private readonly Lock _lock = new();
    private Dictionary<string, SavedValue?>? _values;

    /// <summary>Throws an <see cref="IOException"/> if the saved values cannot be read.</summary>
    public SavedValue? Find(string id)
    {
        lock (_lock)
        {
            return Values.GetValueOrDefault(Key(id));
        }
    }

    /// <summary>
    /// The ids of all remembered values that start with <paramref name="prefix"/>: those of the PC, or those of the signed-in
    /// user if the prefix is one for settings of a user.
    /// </summary>
    public IReadOnlyList<string> Ids(string prefix)
    {
        lock (_lock)
        {
            var key = Key(prefix);
            return Values.Keys.Where(id => id.StartsWith(key, StringComparison.Ordinal))
                .Select(id => id[(key.Length - prefix.Length)..]).ToList();
        }
    }

    /// <summary>Call before changing anything: it throws if the values cannot be saved. A null forgets the id.</summary>
    public void Save(IReadOnlyDictionary<string, SavedValue?> originals)
    {
        if (originals.Count == 0)
        {
            return;
        }
        lock (_lock)
        {
            var updated = new Dictionary<string, SavedValue?>(Values);
            foreach (var (id, value) in originals)
            {
                if (value is null)
                {
                    updated.Remove(Key(id));
                }
                else
                {
                    updated[Key(id)] = value;
                }
            }
            try
            {
                Write(updated);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Nothing was changed, because the current settings could not be saved for Revert: {ex.Message}", ex);
            }
            _values = updated;
        }
    }

    /// <summary>Puts back what was saved before a change that failed. The reason the change failed matters more than a file problem.</summary>
    public void TrySave(IReadOnlyDictionary<string, SavedValue?> savedBefore)
    {
        try
        {
            Save(savedBefore);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>Never throws for a file problem: a leftover entry is harmless, the next Apply replaces it.</summary>
    public void Remove(IEnumerable<string> ids)
    {
        lock (_lock)
        {
            if (ids.Count(id => Values.Remove(Key(id))) == 0)
            {
                return;
            }
            try
            {
                Write(Values);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private Dictionary<string, SavedValue?> Values => _values ??= Load();

    /// <summary>
    /// Throws if there is a file that cannot be read right now, for example because a backup program has it open. Taking
    /// it for empty would make the next write erase everything that was saved.
    /// </summary>
    private Dictionary<string, SavedValue?> Load()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return JsonSerializer.Deserialize(File.ReadAllText(path), OriginalValueJson.Default.DictionaryStringSavedValue) ?? [];
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
            catch (JsonException)
            {
                KeepDamagedFile();
                return []; // Revert falls back to the Windows defaults
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == 5)
                {
                    throw new IOException($"The settings saved for Revert cannot be read, so nothing was changed. Try again in a moment. ({ex.Message})", ex);
                }
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>The next write replaces the file, and a person may still be able to read the values in it.</summary>
    private void KeepDamagedFile()
    {
        try
        {
            File.Copy(path, path + ".damaged", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Writes a temp file first, so a crash cannot leave a half-written file behind.</summary>
    private void Write(Dictionary<string, SavedValue?> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(values, OriginalValueJson.Default.DictionaryStringSavedValue));
        File.Move(temp, path, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, SavedValue>))]
internal sealed partial class OriginalValueJson : JsonSerializerContext;
