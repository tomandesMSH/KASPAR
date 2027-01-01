namespace KASPAR.Services.Tweaks;

/// <summary>
/// Remembers how a switch in one of the tools was before KASPAR changed it, as a number together with its name, so that it
/// can be undone with everything else. Nothing is kept for a switch that is back where it was.
/// </summary>
internal static class SwitchMemory
{
    /// <param name="id">Starts with CurrentUser\ for a setting of the user; see <see cref="OriginalValueStore"/>.</param>
    /// <param name="name">What the user knows the switch as.</param>
    public static void Change(OriginalValueStore originals, string id, string name, int before, int after, Action change)
    {
        var isNew = before != after && originals.Find(id) is null;
        if (isNew)
        {
            originals.Save(new Dictionary<string, SavedValue?> { [id] = new(before, name) });
        }
        try
        {
            change();
        }
        catch (Exception) when (isNew)
        {
            // Or a change made elsewhere later would look like one of KASPAR.
            originals.Remove([id]);
            throw;
        }
        if (originals.Find(id)?.Number == after)
        {
            originals.Remove([id]);
        }
    }

    /// <summary>The remembered switches whose id starts with <paramref name="prefix"/>, without that prefix.</summary>
    public static IReadOnlyList<(string Key, string Name, int Before)> Find(OriginalValueStore originals, string prefix) =>
        originals.Ids(prefix)
            .Select(id => (Key: id[prefix.Length..], Saved: originals.Find(id)))
            .Where(s => s.Saved is { Number: not null, Text.Length: > 0 })
            .Select(s => (s.Key, s.Saved!.Text!, s.Saved.Number!.Value))
            .ToList();
}
