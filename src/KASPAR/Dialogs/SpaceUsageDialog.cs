using System.Diagnostics;
using System.Globalization;
using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static KASPAR.Dialogs.DrivesDialog;

namespace KASPAR.Dialogs;

/// <summary>Shows which folders and files fill a drive. Changes nothing; deleting is left to File Explorer and its Recycle Bin.</summary>
internal static class SpaceUsageDialog
{
    private const int MaxEntries = 40;

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var drives = Drives();
        var windows = Path.GetPathRoot(Environment.SystemDirectory);
        var driveBox = new ComboBox
        {
            ItemsSource = drives.Select(d => d.TrimEnd('\\')).ToList(),
            SelectedIndex = Math.Max(0, drives.FindIndex(d => d.Equals(windows, StringComparison.OrdinalIgnoreCase))),
        };
        AutomationProperties.SetName(driveBox, "Drive");
        var viewBox = new ComboBox { ItemsSource = new[] { "Folders", "Largest files" }, SelectedIndex = 0 };
        AutomationProperties.SetName(viewBox, "What to show");
        var up = new Button { Content = "Up", IsEnabled = false };
        AutomationProperties.SetName(up, "Up one folder");

        var where = Heading("");
        var status = Note("");
        var loading = new ProgressBar { IsIndeterminate = true };
        var list = new StackPanel { Spacing = 2 };
        var scroll = new ScrollViewer { Content = list, Height = 270, Padding = new Thickness(0, 0, 14, 0) };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "What Uses My Space",
            Content = new StackPanel
            {
                Width = 444,
                Spacing = 8,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { driveBox, viewBox, up } },
                    where, status, loading, scroll,
                },
            },
            PrimaryButtonText = "Show in File Explorer",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        SpaceFolder? current = null;
        void Show(SpaceFolder folder)
        {
            current = folder;
            var onlyFiles = viewBox.SelectedIndex == 1;
            where.Text = $"{folder.Path} - {DiskCleanup.FormatSize(folder.Size)}";
            status.Text = (onlyFiles ? "The largest files here and in all folders below. " : "")
                + (SpaceUsage.Explain(folder.Path) is { } explanation ? explanation + " " : "")
                + (folder.Unreadable > 0 ? $"{Count(folder.Unreadable)} folder(s) could not be read and are missing here." : "");
            status.Visibility = status.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            up.IsEnabled = folder.Parent is not null;
            dialog.IsPrimaryButtonEnabled = CanOpenExplorer;

            list.Children.Clear();
            var entries = onlyFiles ? SpaceUsage.LargestFiles(folder, MaxEntries) : SpaceUsage.Entries(folder, MaxEntries);
            foreach (var entry in entries)
            {
                list.Children.Add(EntryRow(entry, folder, onlyFiles, Show, ReportError));
            }
            if (entries.Count == 0)
            {
                list.Children.Add(Note(onlyFiles ? "There are no big files here." : "This folder is empty."));
            }
            scroll.ChangeView(null, 0, null, disableAnimation: true);
        }
        void ReportError(string message)
        {
            status.Text = message;
            status.Visibility = Visibility.Visible;
        }

        CancellationTokenSource? scanning = null;
        async Task ScanAsync()
        {
            scanning?.Cancel();
            using var own = scanning = new CancellationTokenSource();
            var stop = own.Token;
            current = null;
            up.IsEnabled = dialog.IsPrimaryButtonEnabled = false;
            list.Children.Clear();
            where.Text = $"Looking at {driveBox.SelectedItem}";
            ReportError("This can take some minutes. It only reads.");
            loading.Visibility = Visibility.Visible;

            var drive = drives[driveBox.SelectedIndex];
            var queue = dialog.DispatcherQueue;
            try
            {
                var found = await Task.Run(() => SpaceUsage.Scan(drive, (bytes, files) => queue.TryEnqueue(() =>
                {
                    // One that was still waiting must not write over the result, or over another drive.
                    if (scanning == own && current is null)
                    {
                        status.Text = $"{Count(files)} files so far, {DiskCleanup.FormatSize(bytes)}. It only reads.";
                    }
                }), stop), stop);
                if (!stop.IsCancellationRequested)
                {
                    Show(found);
                }
            }
            catch (OperationCanceledException)
            {
                // Another drive was chosen, or the window is closed.
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                ReportError(ex.Message);
            }
            catch (Exception)
            {
                // Of a drive that nobody waits for anymore.
            }
            if (scanning == own)
            {
                scanning = null;
                loading.Visibility = Visibility.Collapsed;
            }
        }

        driveBox.SelectionChanged += (_, _) => _ = ScanAsync();
        viewBox.SelectionChanged += (_, _) =>
        {
            if (current is not null)
            {
                Show(current);
            }
        };
        up.Click += (_, _) =>
        {
            if (current?.Parent is { } parent)
            {
                Show(parent);
            }
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            args.Cancel = true; // stay open
            if (current is not null)
            {
                OpenExplorer(current.Path, select: false, ReportError);
            }
        };

        _ = ScanAsync();
        await dialog.ShowAsync();
        scanning?.Cancel();
        return null;
    }

    private static List<string> Drives()
    {
        var ready = DriveInfo.GetDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady).Select(d => d.Name).ToList();
        return ready.Count > 0 ? ready : [Path.GetPathRoot(Environment.SystemDirectory)!];
    }

    /// <summary>A folder opens here, a file in File Explorer.</summary>
    private static UIElement EntryRow(
        SpaceEntry entry, SpaceFolder shown, bool onlyFiles, Action<SpaceFolder> open, Action<string> reportError)
    {
        var size = DiskCleanup.FormatSize(entry.Size);
        var text = new StackPanel { Spacing = 2, Children = { Heading(entry.Folder is null ? entry.Name : entry.Name + @"\") } };
        if (onlyFiles)
        {
            text.Children.Add(Note(Path.GetDirectoryName(entry.Path)!));
        }
        if (entry.Path is not null && SpaceUsage.Explain(entry.Path) is { } explanation)
        {
            text.Children.Add(Note(explanation));
        }
        text.Children.Add(new ProgressBar { Maximum = 1, Value = shown.Size > 0 ? (double)entry.Size / shown.Size : 0 });

        var sizeText = new TextBlock { Text = size, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sizeText, 1);
        var row = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { text, sizeText },
        };

        var padding = new Thickness(8, 6, 8, 6);
        if (entry.Path is null || (entry.Folder is null && !CanOpenExplorer))
        {
            row.Padding = padding;
            return row;
        }
        var button = new Button
        {
            Content = row,
            Padding = padding,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(button, $"{entry.Name}, {size}");
        if (entry.Folder is null)
        {
            ToolTipService.SetToolTip(button, "Show in File Explorer");
        }
        button.Click += (_, _) =>
        {
            if (entry.Folder is { } folder)
            {
                open(folder);
            }
            else
            {
                OpenExplorer(entry.Path, select: true, reportError);
            }
        };
        return button;
    }

    /// <summary>Started from another account, File Explorer would have the rights and the desktop of that account.</summary>
    private static bool CanOpenExplorer => SignedInUser.Other is null;

    private static void OpenExplorer(string path, bool select, Action<string> reportError)
    {
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            // Names cannot contain quotes. A drive goes without them, because its backslash would escape the last one.
            var target = path.EndsWith('\\') ? path : $"\"{path}\"";
            using var _ = Process.Start(new ProcessStartInfo(explorer, select ? $"/select,{target}" : target) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            reportError(ex.Message);
        }
    }

    private static string Count(long number) => number.ToString("N0", CultureInfo.InvariantCulture);
}
