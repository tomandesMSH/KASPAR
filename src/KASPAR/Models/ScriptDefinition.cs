using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;

namespace KASPAR.Models;

public enum ScriptTag
{
    Safe,
    Moderate,
    Advanced,
}

public sealed class ScriptDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required ScriptTag Tag { get; init; }
    /// <summary>In-process tweak; null for <see cref="Interactive"/> entries, which show <see cref="Dialog"/> instead.</summary>
    public Action? Apply { get; init; }
    public Action? Revert { get; init; }
    /// <summary>Read-only state check; left null when the state cannot be determined reliably.</summary>
    public Func<IRegistryReader, TweakState>? Detect { get; init; }
    /// <summary>The registry values behind the tweak, to show them to the user; null for tweaks that work differently.</summary>
    internal RegistryTweak? RegistryValues { get; init; }
    /// <summary>For a tweak without <see cref="Detect"/>: whether KASPAR has saved something that Revert would bring back.</summary>
    internal Func<OriginalValueStore, bool>? HasSavedChange { get; init; }
    public TweakState GetState(IRegistryReader reader) => Detect?.Invoke(reader) ?? TweakState.Unknown;
    /// <summary>Shows its own dialog and returns the outcome, or null if the user cancelled; only set for <see cref="Interactive"/> entries.</summary>
    public Func<XamlRoot, Task<ScriptResult?>>? Dialog { get; init; }
    public bool Interactive { get; init; }
    /// <summary>Windows picks the change up only after a restart, so the user is told that it is not visible yet.</summary>
    public bool NeedsRestart { get; init; }
    /// <summary>The first Windows build that has what the tweak changes; on an older one it would do nothing. 0 for all.</summary>
    public int MinBuild { get; init; }
    public bool IsSupportedOn(int windowsBuild) => windowsBuild >= MinBuild;
    public string RequiredWindows => WindowsBuild.NameOf(MinBuild);
    /// <summary>The tweak's section in scripts.html of the documentation; null if it has none.</summary>
    public string? DocsAnchor { get; init; }
}
