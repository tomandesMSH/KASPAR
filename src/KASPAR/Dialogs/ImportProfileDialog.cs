using KASPAR.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Shows what importing a profile would change. Returns true only if the user confirms.</summary>
internal static class ImportProfileDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, ProfilePlan plan)
    {
        var content = new StackPanel { Width = 400, Spacing = 14 };
        void AddSection(string title, IEnumerable<string> lines) => content.Children.Add(new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = string.Join("\n", lines), TextWrapping = TextWrapping.Wrap },
            },
        });

        var changes = plan.ToTurnOn.Count > 0;
        if (changes)
        {
            AddSection($"Will change ({plan.ToTurnOn.Count})", plan.ToTurnOn.Select(t => $"{t.Script.Name}: {t.State} \u2192 On"));
        }
        if (plan.AlreadyOn.Count > 0)
        {
            AddSection($"Already on, no change ({plan.AlreadyOn.Count})", plan.AlreadyOn.Select(t => t.Script.Name));
        }
        if (plan.Unsupported.Count > 0)
        {
            AddSection($"Skipped, not supported by this version ({plan.Unsupported.Count})", plan.Unsupported);
        }
        content.Children.Add(new TextBlock
        {
            Text = "Tweaks that are not in the profile stay as they are.",
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.7,
        });

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = changes ? "Import profile" : "Nothing to change",
            Content = new ScrollViewer { Content = content, MaxHeight = 360 },
            PrimaryButtonText = changes ? $"Apply ({plan.ToTurnOn.Count})" : "",
            CloseButtonText = changes ? "Cancel" : "Close",
            DefaultButton = changes ? ContentDialogButton.Primary : ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
