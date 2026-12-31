using KASPAR.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists what KASPAR turned on. Returns the tweaks to revert; none if the user cancelled.</summary>
internal static class UndoAllDialog
{
    public static async Task<List<ScriptDefinition>> ShowAsync(XamlRoot xamlRoot, IReadOnlyList<ScriptDefinition> tweaks)
    {
        TextBlock Text(string text, double opacity = 1) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = opacity };

        var any = tweaks.Count > 0;
        var choices = tweaks.Select(s => (Script: s, Box: new CheckBox { Content = s.Name, IsChecked = true })).ToList();
        var content = new StackPanel { Width = 400, Spacing = 14 };
        content.Children.Add(Text(any
            ? "These tweaks were turned on with KASPAR. Your earlier settings come back; where none are known, the Windows default does."
            : "No tweak that was turned on with KASPAR is on."));
        if (any)
        {
            var section = new StackPanel();
            foreach (var (_, box) in choices)
            {
                section.Children.Add(box);
            }
            content.Children.Add(section);
        }
        content.Children.Add(Text(
            "What was on before KASPAR stays on. Changes made with the tools, such as DNS servers or startup apps, "
            + "stay too. Open the tool to change them back.", 0.7));

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = any ? "Turn off what KASPAR turned on" : "Nothing to turn off",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = any ? $"Turn off ({choices.Count})" : "",
            CloseButtonText = any ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        void UpdateCount(object sender, RoutedEventArgs e)
        {
            var count = choices.Count(c => c.Box.IsChecked == true);
            dialog.PrimaryButtonText = $"Turn off ({count})";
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
