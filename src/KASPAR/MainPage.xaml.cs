using System.Diagnostics;
using KASPAR.Dialogs;
using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Velopack;

namespace KASPAR;

public sealed partial class MainPage : Page
{
    private const string DocsBase = "https://tomandes.eu/KASPARDocs/";

    private readonly List<CategoryViewModel> _categories;
    private readonly List<ScriptCardViewModel> _allCards;
    private readonly UpdateService _updateService = new();
    private readonly IRegistryReader _registry = new SystemRegistryReader();
    private readonly AppliedTweakStore _applied = new(AppliedTweakStore.DefaultPath);
    private readonly HistoryStore _history = new(HistoryStore.DefaultPath);
    private readonly UiStateStore _uiState = new(UiStateStore.DefaultPath);
    private IReadOnlyList<RevertedTweak> _reverted = [];
    /// <summary>The categories that were open before a search or "Only enabled" opened all of them; null without such a filter.</summary>
    private List<CategoryViewModel>? _openBeforeFilter;
    /// <summary>Names of the tweaks changed since KASPAR started that Windows picks up only after a restart.</summary>
    private readonly SortedSet<string> _waitingForRestart = [];
    private readonly List<ScriptCardViewModel> _pinned;
    /// <summary>The tweaks the last run turned on, for the Undo button.</summary>
    private List<ScriptDefinition> _undo = [];
    private readonly ActionQueue _actions;
    /// <summary>The category that was clicked last in the sidebar.</summary>
    private CategoryViewModel? _scrollTarget;

    public MainPage()
    {
        InitializeComponent();
        _actions = new ActionQueue(
            () => VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot).Any(p => p.Child is ContentDialog),
            ex => StatusMessageText.Text = $"Something went wrong: {ex.Message}");

        _categories = ScriptCatalog.Categories
            .Select(c => new CategoryViewModel
            {
                Name = c.Name,
                Scripts = c.Scripts.Select(s => new ScriptCardViewModel(s, WindowsBuild.Number)).ToList(),
            })
            .ToList();
        _allCards = _categories.SelectMany(c => c.Scripts).ToList();

        _pinned = _uiState.LoadPinned()
            .Select(id => _allCards.Find(c => c.Definition.Id == id))
            .OfType<ScriptCardViewModel>()
            .ToList();
        _pinned.ForEach(c => c.IsPinned = true);
        PinnedList.ItemsSource = _pinned.ToList();

        RestoreOpenCategories();
        foreach (var preset in PresetMenuItems())
        {
            PresetsMenu.Items.Add(preset);
        }
        RefreshStates();
        UpdateRevertedBar();
        RevertedBar.IsOpen = _reverted.Count > 0;
        CategoriesList.ItemsSource = _categories;
        CategoryNav.ItemsSource = _categories;

        RepairRevertCheck();

        Loaded += MainPage_Loaded;
    }

    private async void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (!AdminService.IsElevated())
        {
            AdminWarning.IsOpen = true;
        }
        else if (SignedInUser.Other is { } signedIn)
        {
            var admin = Environment.UserName;
            if (signedIn.Sid is null)
            {
                AdminWarning.Title = $"KASPAR is running as {admin}, but {signedIn.Name} is signed in.";
                AdminWarning.Message = $"Tweaks for user settings will change {admin}'s account, and the states below are read from it. "
                    + $"To change {signedIn.Name}'s settings, restart KASPAR and choose No in the administrator prompt.";
            }
            else
            {
                AdminWarning.Severity = InfoBarSeverity.Informational;
                AdminWarning.Title = $"KASPAR changes the settings of {signedIn.Name}, with the administrator rights of {admin}.";
                AdminWarning.Message = $"Some changes show only after {signedIn.Name} signs out and in again.";
            }
            AdminWarning.IsOpen = true;
        }
        await CheckForUpdatesAsync();
    }

    /// <summary>Opens the categories the user left open, or the first one on a new PC, so the page is never just headers.</summary>
    private void RestoreOpenCategories()
    {
        var open = _uiState.LoadOpenCategories();
        foreach (var category in _categories)
        {
            category.IsExpanded = open?.Contains(category.Name) ?? category == _categories[0];
            category.PropertyChanged += (_, e) =>
            {
                // The search and "Only enabled" open everything by themselves; that is not the user's choice.
                if (e.PropertyName == nameof(CategoryViewModel.IsExpanded) && _openBeforeFilter is null)
                {
                    _uiState.SaveOpenCategories(_categories.Where(c => c.IsExpanded).Select(c => c.Name));
                }
            };
        }
    }

    // ─── State ──────────────────────────────────────────────────────────────

    private void RefreshStates()
    {
        foreach (var category in _categories)
        {
            category.RefreshStates(_registry);
        }
        OnSummaryText.Text = $"{_categories.Sum(c => c.OnCount)} of {_categories.Sum(c => c.SwitchableCount)} tweaks on";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var onlyOn = OnlyOnToggle.IsChecked == true;
        var search = SearchBox.Text.Trim();
        foreach (var category in _categories)
        {
            category.ApplyFilter(onlyOn, search);
        }
        ShowPinned();
        NoneVisibleText.Text = search.Length == 0 ? "No enabled tweaks."
            : onlyOn ? $"No enabled tweaks match \"{search}\"."
            : $"No tweaks match \"{search}\".";
        NoneVisibleText.Visibility = _categories.Any(c => c.HasVisibleScripts) ? Visibility.Collapsed : Visibility.Visible;
        UpdateSelectionUi();
    }

    /// <summary>A search or "Only enabled" is about finding cards in the categories, so the pinned ones make room.</summary>
    private void ShowPinned() => PinnedPanel.Visibility =
        _pinned.Count > 0 && OnlyOnToggle.IsChecked != true && string.IsNullOrWhiteSpace(SearchBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ScriptCardViewModel card })
        {
            return;
        }

        card.IsPinned = !card.IsPinned;
        if (card.IsPinned)
        {
            _pinned.Add(card);
        }
        else
        {
            _pinned.Remove(card);
        }
        _uiState.SavePinned(_pinned.Select(c => c.Definition.Id));
        PinnedList.ItemsSource = _pinned.ToList();
        ShowPinned();
        StatusMessageText.Text = card.IsPinned ? $"{card.Name} is pinned to the top of the page." : $"{card.Name} is no longer pinned.";
    }

    private void OnlyOn_Click(object sender, RoutedEventArgs e)
    {
        ApplyFilter();
        if (OnlyOnToggle.IsChecked == true)
        {
            OpenAllCategories();
        }
        else
        {
            RestoreOpenBeforeFilter();
        }
    }

    private void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        ApplyFilter();
        if (!string.IsNullOrWhiteSpace(sender.Text))
        {
            OpenAllCategories();
            // Further down the first results would be above the visible part.
            CardsScroller.ChangeView(null, 0, null, disableAnimation: true);
        }
        else
        {
            RestoreOpenBeforeFilter();
        }
    }

    private void OpenAllCategories()
    {
        _openBeforeFilter ??= _categories.Where(c => c.IsExpanded).ToList();
        foreach (var category in _categories)
        {
            category.IsExpanded = true;
        }
    }

    /// <summary>Does nothing while there still is a search or "Only enabled".</summary>
    private void RestoreOpenBeforeFilter()
    {
        if (_openBeforeFilter is null || OnlyOnToggle.IsChecked == true || !string.IsNullOrWhiteSpace(SearchBox.Text))
        {
            return;
        }
        foreach (var category in _categories)
        {
            category.IsExpanded = _openBeforeFilter.Contains(category);
        }
        _openBeforeFilter = null;
    }

    /// <summary>Opens a category and scrolls to it. A filter that hides the whole category is turned off.</summary>
    private async void CategoryNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CategoryViewModel category })
        {
            return;
        }

        var endsFilter = !category.HasVisibleScripts;
        if (endsFilter)
        {
            OnlyOnToggle.IsChecked = false;
            SearchBox.Text = "";
            // Now and not in Search_TextChanged, which comes later and would close the category again.
            RestoreOpenBeforeFilter();
            ApplyFilter();
        }
        category.IsExpanded = true;
        CategoriesList.UpdateLayout();
        if (CategoriesList.ContainerFromItem(category) is not FrameworkElement header)
        {
            return;
        }

        _scrollTarget = category;
        var place = PlaceInList(header);
        ScrollToTop(header, animate: true);
        // After a filter the cards above come back over several layout passes and push the category down again.
        for (var i = 0; i < 10; i++)
        {
            await Task.Delay(100);
            if (_scrollTarget != category)
            {
                return; // Another category was clicked, and that click does the scrolling now.
            }
            if (PlaceInList(header) is var now && now != place)
            {
                place = now;
                ScrollToTop(header, animate: false);
            }
        }
        if (endsFilter && header.TransformToVisual(CardsScroller).TransformPoint(default).Y is var top
            && (top < 0 || top >= CardsScroller.ActualHeight))
        {
            ScrollToTop(header, animate: false);
        }
    }

    /// <summary>Changes when cards above or below the category appear, but not when the user scrolls.</summary>
    private (double Top, double ListHeight) PlaceInList(FrameworkElement header) =>
        (header.TransformToVisual(CategoriesList).TransformPoint(default).Y, CategoriesList.ActualHeight);

    private static void ScrollToTop(FrameworkElement header, bool animate) => header.StartBringIntoView(
        new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = animate });

    private void SearchAccelerator_Invoked(
        Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    // ─── Tweaks undone since the user turned them on ────────────────────────

    /// <summary>Updates the banner's list. Only startup opens the banner; later calls can just shrink or close it.</summary>
    private void UpdateRevertedBar()
    {
        try
        {
            _reverted = _applied.FindReverted(_allCards.Select(c => c.Definition), _registry);
        }
        catch (IOException)
        {
            _reverted = []; // The banner is only a hint, and the next change says that the list cannot be read.
        }
        RevertedBar.Title = _reverted.Count == 1 ? "Windows reverted 1 tweak" : $"Windows reverted {_reverted.Count} tweaks";
        RevertedList.Text = string.Join("\n", _reverted.Select(r => $"{r.Script.Name} (turned on in build {r.AppliedOnBuild})"))
            + $"\nCurrent Windows build: {WindowsBuild.Current(_registry)}";
        if (_reverted.Count == 0)
        {
            RevertedBar.IsOpen = false;
        }
    }

    /// <summary>Changes the remembered list and refreshes the banner. Returns a warning if the list could not be saved.</summary>
    private string UpdateApplied(Action change)
    {
        var warning = "";
        try
        {
            change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warning = $" (could not save the list of enabled tweaks: {ex.Message})";
        }
        UpdateRevertedBar();
        return warning;
    }

    private async void Reapply_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("reapply", () => RunSilentAsync(_reverted.Select(r => r.Script).ToList(), "Reapplying Tweaks..."));

    private void KeepReverted_Click(object sender, RoutedEventArgs e) =>
        StatusMessageText.Text = "Tweaks left as they are." + UpdateApplied(() => _applied.Remove(_reverted.Select(r => r.Script.Id)));

    // ─── Check at sign-in ───────────────────────────────────────────────────

    /// <summary>
    /// The check runs as the user who signs in, and the list of enabled tweaks is in the files of the administrator whose
    /// password was entered. That user cannot read it, so there would never be a message.
    /// </summary>
    private static bool CanCheckAtSignIn => SignedInUser.Other is null;

    /// <summary>Read each time, because Task Manager and the Startup Apps tool can turn it off too.</summary>
    private void ProfileMenu_Opening(object? sender, object e)
    {
        RevertCheckItem.IsEnabled = CanCheckAtSignIn;
        try
        {
            RevertCheckItem.IsChecked = CanCheckAtSignIn && RevertCheck.IsOn(new SystemRegistry());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            RevertCheckItem.IsChecked = false;
        }
    }

    private void RevertCheck_Click(object sender, RoutedEventArgs e)
    {
        // The click has changed the check mark already.
        var turnOn = RevertCheckItem.IsChecked;
        try
        {
            if (turnOn)
            {
                RevertCheck.TurnOn(new SystemRegistry(), Environment.ProcessPath!);
            }
            else
            {
                RevertCheck.TurnOff(new SystemRegistry());
            }
            StatusMessageText.Text = turnOn
                ? "KASPAR looks at each sign-in whether Windows reverted tweaks, and says so. It does not keep running."
                : "KASPAR no longer starts at sign-in.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StatusMessageText.Text = $"Could not change the check at sign-in: {ex.Message}";
        }
    }

    private static void RepairRevertCheck()
    {
        try
        {
            if (CanCheckAtSignIn)
            {
                RevertCheck.Repair(new SystemRegistry(), Environment.ProcessPath!, File.Exists);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Not worth a message at startup. The menu shows whether the check is on.
        }
    }

    // ─── Presets ────────────────────────────────────────────────────────────

    private IEnumerable<MenuFlyoutItem> PresetMenuItems() => TweakPreset.All.Select(preset =>
    {
        var item = new MenuFlyoutItem { Text = preset.Name };
        ToolTipService.SetToolTip(item, preset.Description);
        item.Click += async (_, _) => await _actions.RunAsync("preset " + preset.Name, () =>
        {
            var plan = preset.ToProfile().Plan(_allCards.Select(c => c.Definition), _registry, WindowsBuild.Number);
            return ApplyPlanAsync(plan, "Applying Preset...", preset.Name, preset.Description);
        });
        return item;
    });

    /// <summary>Lets the user check and trim the plan, then turns on what is left of it.</summary>
    private async Task ApplyPlanAsync(ProfilePlan plan, string runTitle, string title, string? description = null)
    {
        var chosen = await ImportProfileDialog.ShowAsync(XamlRoot, plan, title, description);
        if (chosen.Count > 0)
        {
            await RunSilentAsync(chosen, runTitle);
        }
    }

    // ─── Profile export / import ────────────────────────────────────────────
    // Microsoft.Windows.Storage.Pickers, not Windows.Storage.Pickers: the latter fails in an elevated process.

    private async void ExportProfile_Click(object sender, RoutedEventArgs e)
    {
        var profile = TweakProfile.FromCurrentState(_allCards.Select(c => c.Definition), _registry);
        if (profile.Tweaks!.Count == 0)
        {
            StatusMessageText.Text = "Nothing to export, no tweaks are on.";
            return;
        }

        try
        {
            var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
            {
                SuggestedFileName = "kaspar-profile",
                DefaultFileExtension = ".json",
            };
            picker.FileTypeChoices.Add("KASPAR profile", [".json"]);
            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await File.WriteAllTextAsync(file.Path, profile.ToJson());
            StatusMessageText.Text = $"Exported {profile.Tweaks.Count} enabled tweak(s) to {file.Path}";
        }
        catch (Exception ex)
        {
            StatusMessageText.Text = $"Export failed: {ex.Message}";
        }
    }

    private async void ImportProfile_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("import", ImportProfileAsync);

    private async Task ImportProfileAsync()
    {
        ProfilePlan plan;
        try
        {
            var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId);
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            plan = TweakProfile.Parse(await File.ReadAllTextAsync(file.Path))
                .Plan(_allCards.Select(c => c.Definition), _registry, WindowsBuild.Number);
        }
        catch (Exception ex)
        {
            StatusMessageText.Text = $"Import failed: {ex.Message}";
            return;
        }

        await ApplyPlanAsync(plan, "Applying Profile...", "Import profile");
    }

    // ─── Undo everything ────────────────────────────────────────────────────

    private async void UndoAll_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("undo all", UndoAllAsync);

    private async Task UndoAllAsync()
    {
        RefreshStates();
        var found = _applied.FindToUndo(_allCards.Select(c => c.Definition), _registry, OriginalValueStore.Default);
        // Asking Windows for its features takes several seconds.
        var statusBefore = StatusMessageText.Text;
        StatusMessageText.Text = "Looking for what KASPAR changed...";
        IReadOnlyList<ScriptDefinition> toolChanges;
        try
        {
            toolChanges = await Task.Run(ToolChanges.Find);
        }
        finally
        {
            StatusMessageText.Text = statusBefore;
        }
        var chosen = await UndoAllDialog.ShowAsync(XamlRoot, found, toolChanges);
        if (chosen.Count == 0)
        {
            return;
        }

        await RevertAsync(chosen);
        if (!found.Except(chosen).Any())
        {
            // Windows turned these off already, so there is nothing left to remind the user of.
            StatusMessageText.Text += UpdateApplied(() => _applied.Remove(_reverted.Select(r => r.Script.Id)));
        }
    }

    // ─── Selection ──────────────────────────────────────────────────────────

    private void ScriptCard_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ScriptCardViewModel card })
        {
            card.IsSelected = !card.IsSelected;
            UpdateSelectionUi();
        }
    }

    /// <summary>Only the keyboard and screen readers get here; mouse and touch go through the whole card.</summary>
    private void CardCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { Tag: ScriptCardViewModel card } checkBox)
        {
            card.IsSelected = checkBox.IsChecked == true;
            UpdateSelectionUi();
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var card in _categories.SelectMany(c => c.VisibleScripts).Where(c => c.IsInSelectAll))
        {
            card.IsSelected = true;
        }
        UpdateSelectionUi();
    }

    private void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var card in _allCards)
        {
            card.IsSelected = false;
        }
        UpdateSelectionUi();
    }

    private void UpdateSelectionUi()
    {
        var selected = _allCards.Where(c => c.IsSelected).ToList();
        var count = selected.Count;

        var hidden = count - _categories.Sum(c => c.VisibleScripts.Count(s => s.IsSelected));
        SelectionCountText.Text = hidden == 0 ? $"{count} selected" : $"{count} selected ({hidden} hidden)";
        RunButton.Content = $"Run Tweaks ({count})";
        RunButton.IsEnabled = count > 0;

        var canRevert = count > 0 && selected.All(c => c.Definition.Revert is not null);
        RevertButton.Content = $"Revert ({count})";
        RevertButton.IsEnabled = canRevert;
        ToolTipService.SetToolTip(RevertButton, canRevert || count == 0
            ? null
            : "One or more selected tweaks cannot be reverted");
    }

    // ─── Run / Revert / Restore ─────────────────────────────────────────────

    private async void Run_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("run", () => RunAsync(_allCards.Where(c => c.IsSelected).Select(c => c.Definition).ToList()));

    private async Task RunAsync(List<ScriptDefinition> toRun)
    {
        if (toRun.Count == 0)
        {
            return;
        }

        var interactive = toRun.Where(s => s.Interactive).ToList();
        var silent = toRun.Where(s => !s.Interactive).ToList();

        var results = new List<string>();
        foreach (var s in interactive)
        {
            var result = await s.Dialog!(XamlRoot);
            if (result is not null)
            {
                _history.Add(s.Name, "Run", result);
                results.Add(result.Success
                    ? $"{s.Name}: {result.Message}"
                    : $"{s.Name} failed: {result.Message}");
                StatusMessageText.Text = string.Join(" | ", results);
            }
        }

        if (silent.Count == 0)
        {
            RefreshStates();
            return;
        }

        await RunSilentAsync(silent, "Running Scripts...", results);
    }

    /// <param name="earlierResults">Outcomes of dialogs shown before this run; its summary replaces them in the status line.</param>
    private async Task RunSilentAsync(List<ScriptDefinition> silent, string title, IReadOnlyList<string>? earlierResults = null)
    {
        var dialog = new RunProgressDialog(XamlRoot, title);
        var shown = dialog.ShowAsync();
        foreach (var line in earlierResults ?? [])
        {
            dialog.AddLog(line, RunProgressDialog.LineStyle.Done);
        }

        // They would change nothing the user can see and then be shown as on.
        var skipped = silent.Where(s => !s.IsSupportedOn(WindowsBuild.Number)).ToList();
        foreach (var s in skipped)
        {
            dialog.AddLog($"  {s.Name} - skipped, needs {s.RequiredWindows}", RunProgressDialog.LineStyle.Error);
        }
        silent = silent.Except(skipped).ToList();

        int succeeded = 0, failed = 0;
        var completed = new List<ScriptDefinition>();
        // Undo must not turn off what was on before this run.
        var alreadyOn = silent.Where(s => s.GetState(_registry) == TweakState.On).ToHashSet();
        for (var i = 0; i < silent.Count; i++)
        {
            var s = silent[i];
            dialog.AddLog($"Running: {s.Name}...", RunProgressDialog.LineStyle.Running);
            var result = await ScriptRunner.RunTweakAsync(s.Apply!);
            _history.Add(s.Name, "Run", result);

            if (result.Success)
            {
                dialog.AddLog($"  {s.Name} - completed{Hint(s, result)}", RunProgressDialog.LineStyle.Ok);
                completed.Add(s);
                succeeded++;
            }
            else
            {
                dialog.AddLog($"  {s.Name} - failed: {result.Message}", RunProgressDialog.LineStyle.Error);
                failed++;
            }
            dialog.SetProgress((i + 1) * 100 / silent.Count);
        }

        var summary = failed == 0 && skipped.Count == 0
            ? $"All {succeeded} script(s) completed successfully."
            : $"Done: {succeeded} succeeded, {failed} failed" + (skipped.Count > 0 ? $", {skipped.Count} skipped." : ".");
        dialog.SetProgress(100);
        dialog.AddLog(summary, failed == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        dialog.Finish();

        RefreshStates();
        RemindToRestart(completed);
        OfferUndo(completed.Where(s => s.Revert is not null && !alreadyOn.Contains(s)));
        // Only tweaks confirmed as On are remembered; the rest could never be told apart from a revert by Windows.
        var turnedOn = completed.Where(s => s.GetState(_registry) == TweakState.On).Select(s => s.Id);
        var warning = UpdateApplied(() => _applied.Add(turnedOn, WindowsBuild.Current(_registry)));
        StatusMessageText.Text = $"Last run: {succeeded}/{silent.Count} scripts OK" + (skipped.Count > 0 ? $", {skipped.Count} skipped" : "") + warning;
        // The next action can only open its dialog once this one is closed.
        await shown;
    }

    /// <summary>Shows the Undo button for these tweaks, or hides it if there are none.</summary>
    private void OfferUndo(IEnumerable<ScriptDefinition> turnedOn)
    {
        _undo = turnedOn.ToList();
        UndoButton.Content = $"Undo last run ({_undo.Count})";
        ToolTipService.SetToolTip(UndoButton, "Reverts: " + string.Join(", ", _undo.Select(s => s.Name)));
        UndoButton.Visibility = _undo.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Undo_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("undo", () => RevertAsync(_undo));

    /// <summary>What is left to do before the user sees the change.</summary>
    private static string Hint(ScriptDefinition s, ScriptResult result) =>
        (s.NeedsRestart ? ", restart the PC to see the change" : "") + (result.Note is { } note ? $". {note}" : "");

    /// <summary>Opens the restart bar if one of these tweaks needs it. The user can close it and go on.</summary>
    private void RemindToRestart(IEnumerable<ScriptDefinition> changed)
    {
        var names = changed.Where(s => s.NeedsRestart).Select(s => s.Name).ToList();
        if (names.Count == 0)
        {
            return;
        }
        _waitingForRestart.UnionWith(names);
        RestartBar.Message = $"Windows picks these changes up after a restart: {string.Join(", ", _waitingForRestart)}.";
        RestartBar.IsOpen = true;
    }

    private async void RestartPc_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("restart", RestartPcAsync);

    private async Task RestartPcAsync()
    {
        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Restart the PC now?",
            Content = "Save your work in other programs first.",
            PrimaryButtonText = "Restart now",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            // No waiting time: with one, Windows closes programs by force and unsaved work is lost.
            using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/r /t 0")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            StatusMessageText.Text = $"Could not restart the PC: {ex.Message}";
        }
    }

    private async void Revert_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("revert", () => RevertAsync(
            _allCards.Where(c => c.IsSelected && c.Definition.Revert is not null).Select(c => c.Definition).ToList()));

    private async Task RevertAsync(List<ScriptDefinition> toRevert)
    {
        if (toRevert.Count == 0)
        {
            return;
        }

        var dialog = new RunProgressDialog(XamlRoot, "Reverting Tweaks...");
        var shown = dialog.ShowAsync();

        int succeeded = 0, failed = 0;
        var reverted = new List<ScriptDefinition>();
        for (var i = 0; i < toRevert.Count; i++)
        {
            var s = toRevert[i];
            dialog.AddLog($"Reverting: {s.Name}...", RunProgressDialog.LineStyle.Running);
            var runTask = ScriptRunner.RunTweakAsync(s.Revert!);
            // Longer than the 15 s + 4 s the classic menu tweak may spend waiting for Explorer to close and come back.
            if (await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(20))) != runTask)
            {
                // It cannot be stopped, and going on would call it failed while it still changes Windows.
                dialog.AddLog($"  {s.Name} - takes longer than usual, please wait...", RunProgressDialog.LineStyle.Running);
            }

            var result = await runTask;
            _history.Add(s.Name, "Revert", result);
            if (result.Success)
            {
                dialog.AddLog($"  {s.Name} - reverted{Hint(s, result)}", RunProgressDialog.LineStyle.Ok);
                reverted.Add(s);
                succeeded++;
            }
            else
            {
                dialog.AddLog($"  {s.Name} - failed: {result.Message}", RunProgressDialog.LineStyle.Error);
                failed++;
            }
            dialog.SetProgress((i + 1) * 100 / toRevert.Count);
        }

        var summary = failed == 0
            ? $"All {succeeded} tweak(s) reverted successfully."
            : $"Done: {succeeded} reverted, {failed} failed.";
        dialog.AddLog(summary, failed == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        dialog.Finish();

        RefreshStates();
        RemindToRestart(reverted);
        // What failed can be tried again; the rest of the last run stays undoable.
        OfferUndo(_undo.Except(reverted));
        // Even a failed revert means the user no longer wants the tweak, so stop watching it.
        var warning = UpdateApplied(() => _applied.Remove(toRevert.Select(s => s.Id)));
        StatusMessageText.Text = $"Last revert: {succeeded}/{toRevert.Count} scripts OK" + warning;
        await shown;
    }

    private async void RestorePoint_Click(object sender, RoutedEventArgs e) =>
        await _actions.RunAsync("restore point", CreateRestorePointAsync);

    private async Task CreateRestorePointAsync()
    {
        var obstacle = RestorePoint.Obstacle(_registry);
        if (obstacle != RestorePointObstacle.None && !await AskToTurnOnProtectionAsync(obstacle))
        {
            StatusMessageText.Text = "No restore point was created, because restore points are off in Windows.";
            return;
        }

        var dialog = new RunProgressDialog(XamlRoot, "Creating Restore Point...");
        var shown = dialog.ShowAsync();

        var result = new ScriptResult(true, "");
        if (obstacle == RestorePointObstacle.TurnedOff)
        {
            dialog.AddLog("Turning on System Protection...", RunProgressDialog.LineStyle.Running);
            result = await ScriptRunner.RunTweakAsync(RestorePoint.TurnOn);
            _history.Add("System Protection", "Turn on", result);
        }
        if (result.Success)
        {
            dialog.AddLog("Creating restore point...", RunProgressDialog.LineStyle.Running);
            result = await ScriptRunner.RunTweakAsync(RestorePoint.Create);
            _history.Add("Restore point", "Create", result);
        }
        dialog.AddLog(
            result.Success ? "Restore point created successfully." : $"Failed: {result.Message}",
            result.Success ? RunProgressDialog.LineStyle.Ok : RunProgressDialog.LineStyle.Error);
        dialog.SetProgress(100);
        dialog.Finish();
        await shown;
    }

    /// <summary>Returns true if the user wants System Protection on. If a policy forbids it, this only says so.</summary>
    private async Task<bool> AskToTurnOnProtectionAsync(RestorePointObstacle obstacle)
    {
        var canTurnOn = obstacle == RestorePointObstacle.TurnedOff;
        var question = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = canTurnOn ? "Turn on System Protection?" : "Restore points are turned off by a policy.",
            Content = new TextBlock
            {
                Text = canTurnOn
                    ? "Windows cannot create restore points, because System Protection is off on this PC. KASPAR can turn it on for the "
                        + "Windows drive and then create one. Windows will use some space on that drive for restore points."
                    : "Your organization or another program does not allow System Restore on this PC, so KASPAR cannot create a restore "
                        + "point. Revert still works for every tweak that has it.",
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = canTurnOn ? "Turn on and create" : "",
            CloseButtonText = canTurnOn ? "Cancel" : "Close",
            DefaultButton = canTurnOn ? ContentDialogButton.Primary : ContentDialogButton.Close,
        };
        return await question.ShowAsync() == ContentDialogResult.Primary;
    }

    // ─── Details / history ──────────────────────────────────────────────────

    /// <summary>A tap on a button would otherwise also reach the card and select it.</summary>
    private void CardButton_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e) => e.Handled = true;

    private async void OpenTool_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ScriptCardViewModel card })
        {
            await _actions.RunAsync("open " + card.Definition.Id, () => RunAsync([card.Definition]));
        }
    }

    /// <summary>Runs or reverts one tweak from its right-click menu; the selection stays as it is.</summary>
    private async void QuickAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ScriptCardViewModel card })
        {
            return;
        }

        // Read before waiting, so it does what the menu said.
        var revert = card.QuickActionReverts;
        await _actions.RunAsync("menu " + card.Definition.Id,
            () => revert ? RevertAsync([card.Definition]) : RunAsync([card.Definition]));
    }

    private async void ScriptDetails_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ScriptCardViewModel card })
        {
            await _actions.RunAsync("details " + card.Definition.Id, () => ShowDetailsAsync(card));
        }
    }

    private async Task ShowDetailsAsync(ScriptCardViewModel card)
    {
        // The setting may have been changed outside KASPAR since the last refresh.
        RefreshStates();
        switch (await TweakDetailsDialog.ShowAsync(XamlRoot, card.Definition, _registry))
        {
            case TweakDetailsDialog.Choice.Run:
                await RunAsync([card.Definition]);
                break;
            case TweakDetailsDialog.Choice.Revert:
                await RevertAsync([card.Definition]);
                break;
        }
    }

    private async void ThisPcNav_Click(object sender, RoutedEventArgs e) => await _actions.RunAsync("this pc", async () =>
    {
        RefreshStates();
        await PcInfoDialog.ShowAsync(XamlRoot, _registry, _allCards.Where(c => c.State == TweakState.On).Select(c => c.Name).ToList());
    });

    private async void HistoryNav_Click(object sender, RoutedEventArgs e) => await _actions.RunAsync("history", async () =>
    {
        if (await HistoryDialog.ShowAsync(XamlRoot, _history.Entries))
        {
            _history.Clear();
            StatusMessageText.Text = "History cleared.";
        }
    });

    // ─── Nav / docs links ───────────────────────────────────────────────────

    private void AboutNav_Click(object sender, RoutedEventArgs e) => DocsLauncher.OpenExternal($"{DocsBase}about.html");
    private void DocsNav_Click(object sender, RoutedEventArgs e) => DocsLauncher.OpenExternal($"{DocsBase}index.html");
    private void ScriptDocs_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ScriptCardViewModel card })
        {
            DocsLauncher.OpenExternal($"{DocsBase}scripts.html#{card.Definition.DocsAnchor}");
        }
    }
    private void GitHubNav_Click(object sender, RoutedEventArgs e) => DocsLauncher.OpenExternal("https://github.com/tomandesmsh/KASPAR");
    private void BugNav_Click(object sender, RoutedEventArgs e) => DocsLauncher.OpenExternal($"{DocsBase}bug.html");
    private void SuggestionsNav_Click(object sender, RoutedEventArgs e) => DocsLauncher.OpenExternal("https://forms.gle/pxvZQtuw6dKZWEZv8");

    // ─── Updater ────────────────────────────────────────────────────────────

    private async Task CheckForUpdatesAsync()
    {
        var update = await _updateService.CheckForUpdatesAsync();
        if (update is not null)
        {
            // The check takes a while on a slow connection, so the user may be busy with something else by now.
            await _actions.RunAsync("update", () => OfferUpdateAsync(update));
        }
    }

    private async Task OfferUpdateAsync(UpdateInfo update)
    {
        var confirmDownload = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"KASPAR v{update.TargetFullRelease.Version} is available.",
            Content = "A new version was detected. Do you want to download and install it now?",
            PrimaryButtonText = "Download and Install",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await confirmDownload.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var progressBar = new ProgressBar { Minimum = 0, Maximum = 100, Value = 0 };
        var progressDialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Downloading Update...",
            Content = progressBar,
        };
        // Esc would close it mid-download, and the restart prompt could then collide with another dialog.
        var downloading = true;
        progressDialog.Closing += (_, args) => args.Cancel = downloading;
        var showTask = progressDialog.ShowAsync();

        try
        {
            await _updateService.DownloadUpdatesAsync(update, percent =>
                DispatcherQueue.TryEnqueue(() => progressBar.Value = percent));
        }
        catch (Exception ex)
        {
            StatusMessageText.Text = $"Update download failed: {ex.Message}";
            return;
        }
        finally
        {
            downloading = false;
            progressDialog.Hide();
            // It closes with an animation, and the question below cannot open before that is over.
            await showTask;
        }

        var confirmRestart = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Update downloaded.",
            Content = "KASPAR needs to restart to install the update.",
            PrimaryButtonText = "Restart Now",
            CloseButtonText = "Later",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await confirmRestart.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        try
        {
            _updateService.ApplyUpdatesAndRestart(update);
        }
        catch (Exception ex)
        {
            StatusMessageText.Text = $"Update failed: {ex.Message}";
        }
    }
}
