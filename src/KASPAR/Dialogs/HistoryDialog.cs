using KASPAR.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KASPAR.Dialogs;

/// <summary>Lists what KASPAR did on this PC. Returns true if the user wants the list cleared.</summary>
internal static class HistoryDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, IReadOnlyList<HistoryEntry> entries)
    {
        var content = new StackPanel { Width = 430, Spacing = 12 };
        if (entries.Count == 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Nothing yet. Tweaks you run or revert from now on are listed here.",
                TextWrapping = TextWrapping.Wrap,
            });
        }
        foreach (var day in entries.GroupBy(e => e.Time.LocalDateTime.Date))
        {
            var section = new StackPanel { Spacing = 4 };
            section.Children.Add(new TextBlock
            {
                Text = day.Key.ToString("yyyy-MM-dd"),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            foreach (var entry in day)
            {
                var line = new TextBlock
                {
                    Text = $"{entry.Time.LocalDateTime:HH:mm}  {entry.Action}: {entry.Name}"
                        + (entry.Success ? "" : $" - failed: {entry.Message}"),
                    TextWrapping = TextWrapping.Wrap,
                };
                if (!entry.Success)
                {
                    line.Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0x4D, 0x6D));
                }
                section.Children.Add(line);
            }
            content.Children.Add(section);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "History",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = entries.Count > 0 ? "Clear history" : "",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
