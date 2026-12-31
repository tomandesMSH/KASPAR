using System.ComponentModel;
using System.Runtime.CompilerServices;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KASPAR.Models;

public sealed class ScriptCardViewModel : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isPinned;
    private TweakState _state;

    /// <param name="windowsBuild">The build of this PC, see <see cref="ScriptDefinition.MinBuild"/>.</param>
    public ScriptCardViewModel(ScriptDefinition definition, int windowsBuild)
    {
        Definition = definition;
        IsSupported = definition.IsSupportedOn(windowsBuild);
    }

    public bool IsSupported { get; }
    /// <summary>
    /// False if the tweak is for a newer Windows and not on either. One that is on, for example because an earlier
    /// KASPAR ran it anyway, can still be reverted.
    /// </summary>
    public bool IsUsable => IsSupported || State == TweakState.On;

    public ScriptDefinition Definition { get; }

    public string Name => Definition.Name;
    public string Description => Definition.Description;
    public string TagLabel => Definition.Tag.ToString().ToLowerInvariant();

    public SolidColorBrush TagBrush => Definition.Tag switch
    {
        ScriptTag.Safe => new SolidColorBrush(Color.FromArgb(0xFF, 0x04, 0xA2, 0xCC)),
        ScriptTag.Moderate => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xC8, 0x00)),
        _ => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x4D, 0x6D)),
    };

    public TweakState State
    {
        get => _state;
        private set
        {
            if (_state == value)
            {
                return;
            }
            _state = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateLabel));
            OnPropertyChanged(nameof(StateBrush));
            OnPropertyChanged(nameof(StateHint));
            OnPropertyChanged(nameof(QuickActionLabel));
            OnPropertyChanged(nameof(IsUsable));
        }
    }

    public string StateLabel => IsUsable ? State.ToString() : "N/A";

    public SolidColorBrush StateBrush => State switch
    {
        TweakState.On => new SolidColorBrush(Color.FromArgb(0xFF, 0x3D, 0xDC, 0x84)),
        TweakState.Partial => new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xA6, 0x40)),
        _ => new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x8A, 0x9A)),
    };

    public string StateHint => State switch
    {
        TweakState.On when !IsSupported => $"This tweak is set, but does nothing before {Definition.RequiredWindows}.",
        _ when !IsSupported => $"This tweak needs {Definition.RequiredWindows} or newer.",
        TweakState.On => "This tweak is applied.",
        TweakState.Partial => "Only some of this tweak's settings are in place.",
        TweakState.Off => "This tweak is not applied.",
        _ => "The state of this tweak cannot be determined reliably.",
    };

    /// <summary>Tools open a dialog of their own and are never on or off, so their card has a button instead of a state.</summary>
    public bool IsTool => Definition.Interactive;
    public bool HasState => !IsTool;
    /// <summary>Select All leaves tools out: Run would open one window after another, and Revert would be off.</summary>
    public bool IsInSelectAll => IsUsable && !IsTool;
    public string OpenLabel => $"Open {Name}";

    public bool QuickActionReverts => State == TweakState.On && Definition.Revert is not null;
    /// <summary>What a click in the right-click menu does to this one tweak, whatever else is selected.</summary>
    public string QuickActionLabel =>
        !IsUsable ? $"Needs {Definition.RequiredWindows}" : IsTool ? "Open" : QuickActionReverts ? "Turn off now" : Definition.Detect is not null ? "Turn on now" : "Run now";

    public string DetailsLabel => $"What {Name} changes";

    /// <summary>Pinned cards are also shown at the top of the page.</summary>
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
            {
                return;
            }
            _isPinned = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PinMenuLabel));
            OnPropertyChanged(nameof(PinLabel));
            OnPropertyChanged(nameof(PinGlyph));
        }
    }

    public string PinMenuLabel => IsPinned ? "Unpin" : "Pin to the top";
    /// <summary>The same with the name, for screen readers.</summary>
    public string PinLabel => IsPinned ? $"Unpin {Name}" : $"Pin {Name} to the top";
    public string PinGlyph => IsPinned ? "\uE77A" : "\uE718";

    /// <summary>True if every word occurs in the card's text, its category or the names of its registry values.</summary>
    public bool Matches(IEnumerable<string> words, string categoryName)
    {
        string[] texts = [Name, Description, TagLabel, categoryName, .. Definition.RegistryValues?.ValueNames ?? []];
        return words.All(w => texts.Any(t => t.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Re-reads the state from the registry; never writes.</summary>
    public void RefreshState(IRegistryReader reader) => State = Definition.GetState(reader);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
