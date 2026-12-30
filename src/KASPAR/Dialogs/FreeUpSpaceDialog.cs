using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Shows how much space leftover files take and deletes the kinds the user ticks.</summary>
internal static class FreeUpSpaceDialog
{
    private sealed class Row(CleanupArea area, CheckBox box, TextBlock size)
    {
        public CleanupArea Area => area;
        public CheckBox Box => box;
        public TextBlock SizeText => size;
        /// <summary>Null until it is measured.</summary>
        public long? Bytes { get; set; }
        public bool IsChosen => box.IsChecked == true && Bytes > 0;
    }

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var rows = DiskCleanup.Areas().Select(CreateRow).ToList();
        var content = new StackPanel { Width = 430, Spacing = 12 };
        content.Children.Add(new TextBlock { Text = FreeSpace(), TextWrapping = TextWrapping.Wrap });
        if (SignedInUser.Other is { Sid: not null } user)
        {
            content.Children.Add(new TextBlock { Text = $"Personal files are those of {user.Name}.", TextWrapping = TextWrapping.Wrap });
        }
        foreach (var row in rows)
        {
            content.Children.Add(Layout(row));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Free Up Space",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            var total = rows.Where(r => r.IsChosen).Sum(r => r.Bytes!.Value);
            dialog.PrimaryButtonText = rows.Any(r => r.Bytes is null) ? "Measuring..."
                : total > 0 ? $"Delete {DiskCleanup.FormatSize(total)}"
                : "Delete";
            // Not before everything is measured, so the button always names the whole amount.
            dialog.IsPrimaryButtonEnabled = total > 0 && rows.All(r => r.Bytes is not null);
        }
        foreach (var row in rows)
        {
            row.Box.Checked += (_, _) => Update();
            row.Box.Unchecked += (_, _) => Update();
        }
        Update();

        using var closed = new CancellationTokenSource();
        var measuring = MeasureAsync(rows, Update, closed.Token);
        var choice = await dialog.ShowAsync();
        closed.Cancel();
        await measuring;
        return choice == ContentDialogResult.Primary
            ? await DeleteAsync(xamlRoot, rows.Where(r => r.IsChosen).Select(r => r.Area).ToList())
            : null;
    }

    private static async Task MeasureAsync(List<Row> rows, Action update, CancellationToken closed)
    {
        foreach (var row in rows)
        {
            try
            {
                var bytes = await Task.Run(() => row.Area.Measure(closed), closed);
                row.Bytes = bytes;
                row.SizeText.Text = bytes > 0 ? DiskCleanup.FormatSize(bytes) : "Empty";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                row.Bytes = 0;
                row.SizeText.Text = "Unknown";
                ToolTipService.SetToolTip(row.SizeText, ex.Message);
            }
            row.Box.IsEnabled = row.Bytes > 0;
            row.Box.IsChecked = row.Bytes > 0 && row.Box.IsChecked == true;
            update();
        }
    }

    private static async Task<ScriptResult> DeleteAsync(XamlRoot xamlRoot, List<CleanupArea> areas)
    {
        var progress = new RunProgressDialog(xamlRoot, "Freeing Up Space...");
        var shown = progress.ShowAsync();

        long bytes = 0;
        var skipped = 0;
        var failed = new List<string>();
        for (var i = 0; i < areas.Count; i++)
        {
            var area = areas[i];
            progress.AddLog($"Deleting: {area.Name}...", RunProgressDialog.LineStyle.Running);
            try
            {
                var result = await Task.Run(area.Clean);
                bytes += result.Bytes;
                skipped += result.Skipped;
                progress.AddLog($"  {area.Name} - freed {DiskCleanup.FormatSize(result.Bytes)}"
                    + (result.Skipped > 0 ? $", {result.Skipped} file(s) in use were left" : ""), RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add(area.Name);
                progress.AddLog($"  {area.Name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / areas.Count);
        }

        var message = $"freed {DiskCleanup.FormatSize(bytes)}"
            + (skipped > 0 ? $", {skipped} file(s) in use were left" : "")
            + (failed.Count > 0 ? $", could not clean {string.Join(", ", failed)}" : "");
        progress.AddLog($"Done: {message}. {FreeSpace()}", RunProgressDialog.LineStyle.Done);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;
        return new ScriptResult(failed.Count == 0, message);
    }

    private static string FreeSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            return $"{DiskCleanup.FormatSize(drive.AvailableFreeSpace)} of {DiskCleanup.FormatSize(drive.TotalSize)} "
                + $"are free on {drive.Name.TrimEnd('\\')}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "";
        }
    }

    private static Row CreateRow(CleanupArea area)
    {
        var box = new CheckBox { IsChecked = area.Suggested, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, area.Name);
        return new Row(area, box, new TextBlock { Text = "...", Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
    }

    private static Grid Layout(Row row)
    {
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = row.Area.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                new TextBlock { Text = row.Area.Description, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(row.SizeText, 2);
        return new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { row.Box, text, row.SizeText },
        };
    }
}
