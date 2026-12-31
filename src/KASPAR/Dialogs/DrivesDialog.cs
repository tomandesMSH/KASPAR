using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace KASPAR.Dialogs;

/// <summary>Shows how the drives are doing and which are encrypted, with their recovery keys. Changes nothing.</summary>
internal static class DrivesDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var intro = new TextBlock { Text = "Asking the drives...", TextWrapping = TextWrapping.Wrap };
        var loading = new ProgressBar { IsIndeterminate = true };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { intro, loading } };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Drives & BitLocker",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Copy recovery keys",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        string? keys = null;
        async Task LoadAsync()
        {
            try
            {
                var report = await Task.Run(Drives.Read);
                var disks = report.Disks ?? [];
                intro.Text = disks.Count == 0 ? "Windows did not list any drives."
                    : disks.Any(d => d.NeedsAttention) ? "A drive needs your attention."
                    : "No drive reports a problem. A drive can also fail without a warning, so keep a backup of your files.";
                foreach (var disk in disks)
                {
                    content.Children.Add(Row(disk.Name?.Trim() is { Length: > 0 } name ? name : "Drive", disk.Details, disk.Condition));
                }

                content.Children.Add(Heading("Encryption"));
                if (report.Volumes is not { } volumes)
                {
                    content.Children.Add(Note("Windows did not say whether the drives are encrypted. Not every version has BitLocker."));
                }
                else
                {
                    keys = Drives.KeysToText(volumes, DateTime.Now);
                    content.Children.Add(Note(keys is null
                        ? "Newer PCs often encrypt their drives without asking. None has a recovery key here now."
                        : "Windows can ask for the recovery key after a change to the PC, and without it your files can be lost. "
                            + "Keep the key outside of this PC, for example on paper. Never give it to anyone who calls or writes to you."));
                    foreach (var volume in volumes)
                    {
                        content.Children.Add(VolumeRow(volume));
                    }
                }
                dialog.IsPrimaryButtonEnabled = keys is not null;
            }
            catch (Exception ex)
            {
                intro.Text = ex.Message;
            }
            loading.Visibility = Visibility.Collapsed;
        }
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true; // stay open
            dialog.PrimaryButtonText = keys is not null && Copy(keys) ? "Copied" : "Could not copy, try again";
        };

        // PowerShell takes some seconds, so the window opens before the answer is there.
        _ = LoadAsync();
        await dialog.ShowAsync();
        return null;
    }

    private static bool Copy(string text)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(text);
            // Neither kept in the clipboard history nor sent to other devices of the user.
            var copied = Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            Clipboard.Flush(); // keeps the text after KASPAR is closed
            return copied;
        }
        catch (Exception)
        {
            // Another program can hold the clipboard for a moment.
            return false;
        }
    }

    /// <summary>The key only shows after a click, because others may see the screen.</summary>
    private static StackPanel VolumeRow(EncryptedVolume volume)
    {
        var row = Row(volume.Name, volume.State);
        if (volume.UsableKeys.Count == 0)
        {
            return row;
        }
        var key = new TextBlock
        {
            Text = string.Join(Environment.NewLine, volume.UsableKeys.Select(Drives.Describe)),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Visibility = Visibility.Collapsed,
        };
        var show = new HyperlinkButton { Content = "Show recovery key", Padding = new Thickness(0) };
        AutomationProperties.SetName(show, $"Show recovery key of {volume.Name}");
        show.Click += (_, _) =>
        {
            show.Visibility = Visibility.Collapsed;
            key.Visibility = Visibility.Visible;
        };
        row.Children.Add(show);
        row.Children.Add(key);
        return row;
    }

    internal static StackPanel Row(string name, params string[] lines)
    {
        var row = new StackPanel { Children = { Heading(name) } };
        foreach (var line in lines.Where(l => l.Length > 0))
        {
            row.Children.Add(Note(line));
        }
        return row;
    }

    internal static TextBlock Heading(string text) =>
        new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

    internal static TextBlock Note(string text) =>
        new() { Text = text, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
}
