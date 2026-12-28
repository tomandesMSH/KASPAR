using System.ComponentModel;
using KASPAR.Services.Tweaks;

namespace KASPAR.Models;

public sealed class CategoryViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<ScriptCardViewModel>? _visibleScripts;
    private bool _isExpanded;

    public required string Name { get; init; }
    public required IReadOnlyList<ScriptCardViewModel> Scripts { get; init; }

    /// <summary>The cards that pass the current filter.</summary>
    public IReadOnlyList<ScriptCardViewModel> VisibleScripts => _visibleScripts ?? Scripts;
    public bool HasVisibleScripts => VisibleScripts.Count > 0;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    /// <summary>Hidden cards are deselected, so Run/Revert never touches something the user cannot see.</summary>
    public void ApplyFilter(bool onlyOn)
    {
        var visible = Scripts.Where(s => !onlyOn || s.State == TweakState.On).ToList();
        foreach (var hidden in Scripts.Except(visible))
        {
            hidden.IsSelected = false;
        }

        if (visible.SequenceEqual(VisibleScripts))
        {
            return;
        }
        _visibleScripts = visible;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VisibleScripts)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasVisibleScripts)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
