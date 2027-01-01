using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists optional parts of Windows, each with a switch. Nothing changes until Save.</summary>
internal static class WindowsFeaturesDialog
{
    private sealed record Row(FeatureState State, ToggleSwitch Switch)
    {
        public bool IsChanged => Switch.IsOn != State.IsOn;
    }

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var intro = new TextBlock { Text = "Reading the features of this Windows...", TextWrapping = TextWrapping.Wrap };
        var loading = new ProgressBar { IsIndeterminate = true };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { intro, loading } };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Windows Features",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        var rows = new List<Row>();
        async Task LoadAsync()
        {
            try
            {
                var features = await Task.Run(OptionalFeatures.List);
                intro.Text = "Turn on what you need and turn off what you do not. Your files stay. A change can take some minutes.";
                foreach (var state in features)
                {
                    var toggle = StartupAppsDialog.CreateSwitch(state.Feature.Name, state.IsOn);
                    rows.Add(new Row(state, toggle));
                    toggle.Toggled += (_, _) => dialog.IsPrimaryButtonEnabled = rows.Any(r => r.IsChanged);
                    content.Children.Add(StartupAppsDialog.Row(state.Feature.Name,
                        state.IsPending ? $"Turned {(state.IsOn ? "on" : "off")} after the next restart" : state.Feature.Description,
                        state.Feature.Description, toggle));
                }
            }
            catch (Exception ex)
            {
                intro.Text = ex.Message;
            }
            loading.Visibility = Visibility.Collapsed;
        }

        // DISM takes several seconds, so the window opens before the list is there.
        _ = LoadAsync();
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await SaveAsync(xamlRoot, "Changing Windows Features...", rows.Where(r => r.IsChanged)
                .Select(r => new Change(r.State.Feature.Name, r.Switch.IsOn, (on, percent) =>
                    OptionalFeatures.Set(r.State, on, OriginalValueStore.Default, (feature, turnOn) => OptionalFeatures.Set(feature, turnOn, percent))))
                .ToList())
            : null;
    }

    /// <param name="Set">Gets whether to turn it on and a callback for its progress. Returns true if a restart has to finish it.</param>
    internal sealed record Change(string Name, bool On, Func<bool, Action<int>, bool> Set);

    /// <summary>Makes the changes one after another in a progress window. One that fails does not stop the others.</summary>
    internal static async Task<ScriptResult> SaveAsync(XamlRoot xamlRoot, string title, IReadOnlyList<Change> changes)
    {
        var progress = new RunProgressDialog(xamlRoot, title);
        var shown = progress.ShowAsync();

        List<string> on = [], off = [], failed = [];
        var needsRestart = false;
        for (var i = 0; i < changes.Count; i++)
        {
            var (name, enable, set) = changes[i];
            var before = i;
            progress.AddLog($"Turning {(enable ? "on" : "off")}: {name}...", RunProgressDialog.LineStyle.Running);
            // Created here, so it reports on the thread of the window.
            IProgress<int> percent = new Progress<int>(p => progress.SetProgress((before * 100 + p) / changes.Count));
            try
            {
                var restart = await Task.Run(() => set(enable, percent.Report));
                needsRestart |= restart;
                (enable ? on : off).Add(name);
                progress.AddLog($"  {name} - done{(restart ? ", restart the PC to finish" : "")}", RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add($"{name} ({ex.Message})");
                progress.AddLog($"  {name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / changes.Count);
        }

        progress.AddLog($"Done: {on.Count + off.Count} succeeded, {failed.Count} failed.",
            failed.Count == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;

        var parts = new[] { ("turned off", off), ("turned on", on), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts) + (needsRestart ? ". Restart the PC to finish" : ""));
    }
}
