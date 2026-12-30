using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists common problems and runs the repairs for the ones the user ticks.</summary>
internal static class FixProblemsDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var content = new StackPanel { Width = 430, Spacing = 12 };
        content.Children.Add(new TextBlock { Text = "What does not work? Tick it to repair it.", TextWrapping = TextWrapping.Wrap });
        var rows = Repairs.All.Select(repair => (Repair: repair, Box: CreateBox(repair))).ToList();
        foreach (var (_, box) in rows)
        {
            content.Children.Add(box);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Fix Problems",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            var count = rows.Count(r => r.Box.IsChecked == true);
            dialog.PrimaryButtonText = $"Repair ({count})";
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        foreach (var (_, box) in rows)
        {
            box.Checked += (_, _) => Update();
            box.Unchecked += (_, _) => Update();
        }
        Update();

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await RunAsync(xamlRoot, rows.Where(r => r.Box.IsChecked == true).Select(r => r.Repair).ToList())
            : null;
    }

    private static async Task<ScriptResult> RunAsync(XamlRoot xamlRoot, List<Repair> repairs)
    {
        var progress = new RunProgressDialog(xamlRoot, "Repairing...");
        var shown = progress.ShowAsync();

        List<string> done = [], failed = [];
        var needsRestart = false;
        for (var i = 0; i < repairs.Count; i++)
        {
            var repair = repairs[i];
            var before = i;
            progress.AddLog($"Repairing: {repair.Name}...", RunProgressDialog.LineStyle.Running);
            // Created here, so it reports on the thread of the window.
            IProgress<int> percent = new Progress<int>(p => progress.SetProgress((before * 100 + p) / repairs.Count));
            try
            {
                await Task.Run(() => repair.Run(percent.Report));
                done.Add(repair.Name);
                needsRestart |= repair.NeedsRestart;
                progress.AddLog($"  {repair.Name} - done{(repair.NeedsRestart ? ", restart the PC to finish" : "")}",
                    RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add($"{repair.Name} ({ex.Message})");
                progress.AddLog($"  {repair.Name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / repairs.Count);
        }

        progress.AddLog($"Done: {done.Count} succeeded, {failed.Count} failed.",
            failed.Count == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;

        var parts = new[] { ("repaired", done), ("could not repair", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts) + (needsRestart ? ". Restart the PC to finish" : ""));
    }

    private static CheckBox CreateBox(Repair repair)
    {
        var box = new CheckBox
        {
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = repair.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { Text = repair.Description, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        AutomationProperties.SetName(box, repair.Name);
        return box;
    }
}
