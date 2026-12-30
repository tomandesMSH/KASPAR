using System.Text.Json;
using System.Text.Json.Serialization;
using KASPAR.Models;
using KASPAR.Services.Tweaks;

namespace KASPAR.Services;

/// <summary>A portable list of enabled tweaks. Holds catalog ids only, so a file can never bring its own registry writes.</summary>
internal sealed record TweakProfile(string? Format, int Version, IReadOnlyList<string>? Tweaks)
{
    private const string FormatName = "kaspar-profile";
    private const int CurrentVersion = 1;

    /// <summary>Everything that is On right now. Partial and Unknown tweaks are left out.</summary>
    public static TweakProfile FromCurrentState(IEnumerable<ScriptDefinition> scripts, IRegistryReader reader) =>
        FromIds(scripts.Where(s => s.GetState(reader) == TweakState.On).Select(s => s.Id).ToList());

    public static TweakProfile FromIds(IReadOnlyList<string> ids) => new(FormatName, CurrentVersion, ids);

    public string ToJson() => JsonSerializer.Serialize(this, TweakProfileJson.Default.TweakProfile);

    /// <exception cref="FormatException">The text is not a profile this version can read; the message is user-facing.</exception>
    public static TweakProfile Parse(string json)
    {
        TweakProfile? profile;
        try
        {
            profile = JsonSerializer.Deserialize(json, TweakProfileJson.Default.TweakProfile);
        }
        catch (JsonException)
        {
            profile = null;
        }

        if (profile is not { Format: FormatName, Version: > 0, Tweaks: not null } || profile.Tweaks.Contains(null!))
        {
            throw new FormatException("This file is not a KASPAR profile.");
        }
        if (profile.Version > CurrentVersion)
        {
            throw new FormatException("This profile was made by a newer version of KASPAR.");
        }
        return profile;
    }

    /// <summary>Works out what importing would do, without changing anything.</summary>
    public ProfilePlan Plan(IEnumerable<ScriptDefinition> scripts, IRegistryReader reader, int windowsBuild)
    {
        // Entries without Detect are one-off actions or dialogs; they are never exported and cannot be previewed.
        var supported = scripts.Where(s => s.Detect is not null && s.Apply is not null && Tweaks!.Contains(s.Id))
            .Select(s => new PlannedTweak(s, s.GetState(reader)))
            .ToList();
        return new ProfilePlan(
            supported.Where(t => t.State != TweakState.On && t.Script.IsSupportedOn(windowsBuild)).ToList(),
            supported.Where(t => t.State == TweakState.On).ToList(),
            supported.Where(t => t.State != TweakState.On && !t.Script.IsSupportedOn(windowsBuild)).ToList(),
            Tweaks!.Distinct().Except(supported.Select(t => t.Script.Id)).ToList());
    }
}

internal sealed record PlannedTweak(ScriptDefinition Script, TweakState State);

/// <param name="NeedNewerWindows">Known tweaks that would do nothing on this PC.</param>
/// <param name="Unsupported">Ids this version of KASPAR cannot turn on.</param>
internal sealed record ProfilePlan(
    IReadOnlyList<PlannedTweak> ToTurnOn, IReadOnlyList<PlannedTweak> AlreadyOn,
    IReadOnlyList<PlannedTweak> NeedNewerWindows, IReadOnlyList<string> Unsupported);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(TweakProfile))]
internal sealed partial class TweakProfileJson : JsonSerializerContext;
