using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists what KASPAR changed. Returns what to revert; nothing if the user cancelled.</summary>
internal static class UndoAllDialog
{
    /// <param name="toolChanges">From <see cref="ToolChanges.Find()"/>.</param>
    public static async Task<List<ScriptDefinition>> ShowAsync(
        XamlRoot xamlRoot, IReadOnlyList<ScriptDefinition> tweaks, IReadOnlyList<ScriptDefinition> toolChanges)
    {
        TextBlock Text(string text, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };

        var any = tweaks.Count + toolChanges.Count > 0;
        var choices = new List<(ScriptDefinition Script, CheckBox Box)>();
        var content = new StackPanel { Width = 400, Spacing = 14 };
        content.Children.Add(Text(any
            ? "These changes were made with KASPAR. Your earlier settings come back; where none are known, the Windows default does."
            : "No change that was made with KASPAR and can be undone here is left."));
        void AddSection(string heading, IReadOnlyList<ScriptDefinition> scripts, Func<ScriptDefinition, string> label)
        {
            if (scripts.Count == 0)
            {
                return;
            }
            var section = new StackPanel
            {
                Children = { new TextBlock { Text = heading, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold } },
            };
            foreach (var script in scripts)
            {
                var box = new CheckBox
                {
                    Content = new TextBlock { Text = label(script), TextWrapping = TextWrapping.Wrap },
                    IsChecked = true,
                };
                AutomationProperties.SetName(box, label(script));
                choices.Add((script, box));
                section.Children.Add(box);
            }
            content.Children.Add(section);
        }
        AddSection("Tweaks to turn off", tweaks, s => s.Name);
        AddSection("Changes made with the tools", toolChanges, s => $"{s.Name} \u2192 {s.Description}");
        content.Children.Add(Text(
            "What was on before KASPAR stays on. Power plans you created stay too, and so do the options of the power button. "
            + "Open the tool to change them. Windows features can take some minutes and may need a restart.", 0.7));

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = any ? "Undo what KASPAR changed" : "Nothing to undo",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = any ? $"Undo ({choices.Count})" : "",
            CloseButtonText = any ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        void UpdateCount(object sender, RoutedEventArgs e)
        {
            var count = choices.Count(c => c.Box.IsChecked == true);
            dialog.PrimaryButtonText = $"Undo ({count})";
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        foreach (var (_, box) in choices)
        {
            box.Checked += UpdateCount;
            box.Unchecked += UpdateCount;
        }

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? choices.Where(c => c.Box.IsChecked == true).Select(c => c.Script).ToList()
            : [];
    }
}
