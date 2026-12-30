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

    public int OnCount => Scripts.Count(s => s.State == TweakState.On);
    /// <summary>Every card, so the total matches what the category shows.</summary>
    public int TotalCount => Scripts.Count;
    /// <summary>False if the category has only tools and one-off actions, which are never on or off.</summary>
    private bool CanBeOn => Scripts.Any(s => s.Definition.Detect is not null);
    /// <summary>Empty if nothing in the category can be on.</summary>
    public string OnSummary => CanBeOn ? $"{OnCount} of {TotalCount} on" : "";
    /// <summary>The same numbers for the narrow sidebar.</summary>
    public string ShortOnSummary => CanBeOn ? $"{OnCount}/{TotalCount}" : "";
    public string GoToLabel => $"Go to {Name}";

    public void RefreshStates(IRegistryReader reader)
    {
        foreach (var card in Scripts)
        {
            card.RefreshState(reader);
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OnSummary)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShortOnSummary)));
    }

    /// <summary>
    /// Cards hidden by <paramref name="onlyOn"/> are deselected, so Run/Revert never touches them unnoticed. The search
    /// keeps the selection, so tweaks can be picked one search after another; the page shows how many are out of sight.
    /// </summary>
    public void ApplyFilter(bool onlyOn, string search = "")
    {
        var allowed = Scripts.Where(s => !onlyOn || s.State == TweakState.On).ToList();
        foreach (var hidden in Scripts.Except(allowed))
        {
            hidden.IsSelected = false;
        }

        var words = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var visible = allowed.Where(s => s.Matches(words, Name)).ToList();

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
