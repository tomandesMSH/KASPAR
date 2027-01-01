using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using static KASPAR.Dialogs.DrivesDialog;

namespace KASPAR.Dialogs;

/// <summary>Shows what crashed in the last weeks and what may help. Changes nothing.</summary>
internal static class CrashHistoryDialog
{
    private const int MaxPrograms = 15;

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var intro = new TextBlock { Text = "Reading the event log of Windows...", TextWrapping = TextWrapping.Wrap };
        var loading = new ProgressBar { IsIndeterminate = true };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { intro, loading } };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Crash History",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Copy report",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        CrashReport? report = null;
        async Task LoadAsync()
        {
            try
            {
                report = await Task.Run(CrashHistory.Read);
                intro.Text = report switch
                {
                    { IsEmpty: true } => $"Windows recorded no crashes in the last {CrashHistory.Days} days.",
                    { Windows.Count: 0 } => $"Windows itself did not crash in the last {CrashHistory.Days} days, but something else went wrong.",
                    _ => $"Windows crashed or went off without shutting down in the last {CrashHistory.Days} days. "
                        + "The times are when it started again. The advice is what usually helps, not a certain cause.",
                };
                foreach (var entry in report.Windows.Concat(report.Hardware))
                {
                    content.Children.Add(Row(entry.Title, entry.When, entry.Advice ?? ""));
                }
                if (report.Programs.Count > 0)
                {
                    content.Children.Add(Heading("Programs"));
                    content.Children.Add(Note("If only one program crashes, update it or install it again. "
                        + "If many different ones do, the memory or Windows itself may be damaged."));
                    foreach (var program in report.Programs.Take(MaxPrograms))
                    {
                        content.Children.Add(Row(program.Title, program.When, program.Advice ?? ""));
                    }
                    if (report.Programs.Count > MaxPrograms)
                    {
                        content.Children.Add(Note($"And {report.Programs.Count - MaxPrograms} more, which are in the report to copy."));
                    }
                }
                if (report.IsCut)
                {
                    content.Children.Add(Note(CrashHistory.CutNote));
                }
                dialog.IsPrimaryButtonEnabled = !report.IsEmpty;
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
            try
            {
                var data = new DataPackage();
                data.SetText(CrashHistory.ToText(report!, DateTime.Now));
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

        // A big event log takes some seconds, so the window opens before the answer is there.
        _ = LoadAsync();
        await dialog.ShowAsync();
        return null;
    }
}
