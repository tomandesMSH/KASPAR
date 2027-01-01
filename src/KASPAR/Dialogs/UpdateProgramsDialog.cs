using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists the programs that have a newer version and updates the ones the user leaves ticked.</summary>
internal static class UpdateProgramsDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var rows = new List<(ProgramUpdate Update, CheckBox Box)>();
        var summary = new TextBlock { Text = "Looking for updates. This can take a minute...", TextWrapping = TextWrapping.Wrap };
        var loading = new ProgressBar { IsIndeterminate = true };
        var all = new CheckBox { Content = "All programs", Visibility = Visibility.Collapsed };
        var list = new StackPanel { Spacing = 10 };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Update Programs",
            Content = new StackPanel
            {
                Width = 430,
                Spacing = 12,
                Children =
                {
                    summary,
                    loading,
                    all,
                    new ScrollViewer { Content = list, MaxHeight = 270, Padding = new Thickness(0, 0, 14, 0) },
                },
            },
            PrimaryButtonText = "Update",
            IsPrimaryButtonEnabled = false,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void UpdateButton()
        {
            var chosen = rows.Count(r => r.Box.IsChecked == true);
            dialog.PrimaryButtonText = chosen == 0 ? "Update" : $"Update ({chosen})";
            dialog.IsPrimaryButtonEnabled = chosen > 0;
            all.IsChecked = chosen == 0 ? false : chosen == rows.Count ? true : null;
        }
        // Click and not Checked, which would also come when a single program changes this box.
        all.Click += (_, _) =>
        {
            var tick = rows.Any(r => r.Box.IsChecked != true);
            rows.ForEach(r => r.Box.IsChecked = tick);
            UpdateButton();
        };

        async Task LoadAsync()
        {
            try
            {
                var updates = await Task.Run(Winget.FindUpdates);
                foreach (var update in updates)
                {
                    var box = CreateBox(update);
                    box.Click += (_, _) => UpdateButton();
                    rows.Add((update, box));
                    list.Children.Add(box);
                }
                summary.Text = updates.Count == 0
                    ? "No updates found. winget, the package manager of Windows, does not know every program."
                    : "Save your work first: an open program may be closed to update it. Not every program is known to winget, "
                        + "the package manager of Windows that finds and installs these updates.";
                all.Visibility = updates.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                UpdateButton();
            }
            catch (Exception ex)
            {
                summary.Text = $"Could not look for updates: {ex.Message}";
            }
            loading.Visibility = Visibility.Collapsed;
        }

        // Not waited for: after Cancel nobody needs the list, and winget may take a while.
        _ = LoadAsync();
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await UpdateAsync(xamlRoot, rows.Where(r => r.Box.IsChecked == true).Select(r => r.Update).ToList())
            : null;
    }

    private static async Task<ScriptResult> UpdateAsync(XamlRoot xamlRoot, List<ProgramUpdate> updates)
    {
        var progress = new RunProgressDialog(xamlRoot, "Updating Programs...");
        var shown = progress.ShowAsync();

        List<string> updated = [], failed = [];
        var needsRestart = false;
        for (var i = 0; i < updates.Count; i++)
        {
            var update = updates[i];
            progress.AddLog($"Updating: {update.Name} to {update.Available} ({i + 1} of {updates.Count})...", RunProgressDialog.LineStyle.Running);
            try
            {
                var restart = await Task.Run(() => Winget.Update(update));
                needsRestart |= restart;
                updated.Add(update.Name);
                progress.AddLog($"  {update.Name} - updated{(restart ? ", restart the PC to finish" : "")}", RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add($"{update.Name} ({ex.Message})");
                progress.AddLog($"  {update.Name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / updates.Count);
        }

        progress.AddLog($"Done: {updated.Count} updated, {failed.Count} failed.",
            failed.Count == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;

        var parts = new[] { ("updated", updated), ("could not update", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts) + (needsRestart ? ". Restart the PC to finish" : ""));
    }

    private static CheckBox CreateBox(ProgramUpdate update)
    {
        var versions = $"{update.Installed} to {update.Available}" + (update.Suggested ? "" : ". Usually updates itself");
        var box = new CheckBox
        {
            IsChecked = update.Suggested,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = update.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = versions, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        AutomationProperties.SetName(box, update.Name);
        ToolTipService.SetToolTip(box, update.Program.Id);
        return box;
    }
}
