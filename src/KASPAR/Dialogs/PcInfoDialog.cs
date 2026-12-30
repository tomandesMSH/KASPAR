using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace KASPAR.Dialogs;

/// <summary>Shows the Windows version, the hardware and the free disk space, with a button that copies all of it.</summary>
internal static class PcInfoDialog
{
    /// <param name="tweaksOn">Names of the tweaks that are on, for the copied text.</param>
    public static async Task ShowAsync(XamlRoot xamlRoot, IRegistryReader registry, IReadOnlyList<string> tweaksOn)
    {
        var rows = PcInfo.Read(registry);
        var drives = Drives();
        var version = typeof(PcInfoDialog).Assembly.GetName().Version?.ToString(3) ?? "unknown";

        var content = new StackPanel { Width = 430, Spacing = 10 };
        foreach (var (label, text) in rows)
        {
            content.Children.Add(Row(label, text));
        }
        foreach (var drive in drives)
        {
            content.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    Row($"Drive {drive.Name}", drive.Text),
                    new ProgressBar { Minimum = 0, Maximum = 100, Value = drive.PercentUsed },
                },
            });
        }
        content.Children.Add(Row("KASPAR", version));

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "This PC",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Copy",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true; // stay open
            try
            {
                var data = new DataPackage();
                data.SetText(PcInfo.ToText(rows, drives.Select(d => $"Drive {d.Name} {d.Text}"), version, tweaksOn));
                Clipboard.SetContent(data);
                Clipboard.Flush(); // keeps the text after KASPAR is closed
                dialog.PrimaryButtonText = "Copied";
            }
            catch (Exception)
            {
                // Another program can hold the clipboard for a moment.
                dialog.PrimaryButtonText = "Could not copy, try again";
            }
        };
        await dialog.ShowAsync();
    }

    private static List<(string Name, string Text, double PercentUsed)> Drives()
    {
        var drives = new List<(string, string, double)>();
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try
            {
                drives.Add((
                    drive.Name.TrimEnd('\\'),
                    $"{DiskCleanup.FormatSize(drive.AvailableFreeSpace)} free of {DiskCleanup.FormatSize(drive.TotalSize)}",
                    100 - 100.0 * drive.AvailableFreeSpace / drive.TotalSize));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not formatted, or locked by BitLocker.
            }
        }
        return drives;
    }

    private static Grid Row(string label, string text)
    {
        var value = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        Grid.SetColumn(value, 1);
        return new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(100) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { new TextBlock { Text = label, Opacity = 0.7 }, value },
        };
    }
}
