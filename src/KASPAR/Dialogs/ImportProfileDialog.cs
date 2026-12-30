using KASPAR.Models;
using KASPAR.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Shows what a profile or preset would change. Returns the tweaks to turn on; none if the user cancelled.</summary>
internal static class ImportProfileDialog
{
    public static async Task<List<ScriptDefinition>> ShowAsync(
        XamlRoot xamlRoot, ProfilePlan plan, string title = "Import profile", string? description = null)
    {
        var content = new StackPanel { Width = 400, Spacing = 14 };
        TextBlock Heading(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        void AddSection(string heading, IEnumerable<string> lines) => content.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Heading(heading),
                new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap },
            },
        });

        if (description is not null)
        {
            content.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        }

        var changes = plan.ToTurnOn.Count > 0;
        var choices = plan.ToTurnOn.Select(t => (t.Script, Box: new CheckBox
        {
            Content = $"{t.Script.Name}: {t.State} \u2192 On",
            IsChecked = true,
        })).ToList();
        if (changes)
        {
            var section = new StackPanel { Children = { Heading($"Will change ({plan.ToTurnOn.Count})") } };
            foreach (var (_, box) in choices)
            {
                section.Children.Add(box);
            }
            content.Children.Add(section);
        }
        if (plan.AlreadyOn.Count > 0)
        {
            AddSection($"Already on, no change ({plan.AlreadyOn.Count})", plan.AlreadyOn.Select(t => t.Script.Name));
        }
        if (plan.NeedNewerWindows.Count > 0)
        {
            AddSection($"Skipped, not in this version of Windows ({plan.NeedNewerWindows.Count})",
                plan.NeedNewerWindows.Select(t => $"{t.Script.Name}: needs {t.Script.RequiredWindows}"));
        }
        if (plan.Unsupported.Count > 0)
        {
            AddSection($"Skipped, not supported by this version of KASPAR ({plan.Unsupported.Count})", plan.Unsupported);
        }
        content.Children.Add(new TextBlock
        {
            Text = "Tweaks that are not listed here stay as they are.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = changes ? title : $"{title}: nothing to change",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = changes ? $"Apply ({choices.Count})" : "",
            CloseButtonText = changes ? "Cancel" : "Close",
            DefaultButton = changes ? ContentDialogButton.Primary : ContentDialogButton.Close,
        };
        void UpdateCount(object sender, RoutedEventArgs e)
        {
            var count = choices.Count(c => c.Box.IsChecked == true);
            dialog.PrimaryButtonText = $"Apply ({count})";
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
