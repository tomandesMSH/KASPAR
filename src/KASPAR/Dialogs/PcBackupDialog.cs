using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace KASPAR.Dialogs;

/// <summary>Saves drivers, Wi-Fi networks and lists to a folder before Windows is installed again, and restores them.</summary>
internal static class PcBackupDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var parent = SignedInUser.DocumentsFolder();
        var rows = PcBackup.ToSave(new SystemRegistry()).Select(part => (Part: part, Box: CreateBox(part))).ToList();
        var location = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var warning = CreateNote("");
        var change = new Button { Content = "Change folder..." };

        var content = new StackPanel { Width = 430, Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "For installing Windows again. Your own files are not part of this backup.",
            TextWrapping = TextWrapping.Wrap,
        });
        rows.ForEach(r => content.Children.Add(r.Box));
        content.Children.Add(location);
        content.Children.Add(warning);
        content.Children.Add(change);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Back Up for Reinstall",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            SecondaryButtonText = "Restore...",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            location.Text = $"Saved in a new folder in {parent}";
            warning.Text = "This folder is on the Windows drive, which is usually erased. Choose a USB stick or another drive, or copy the backup there.";
            warning.Visibility = PcBackup.IsOnWindowsDrive(parent) ? Visibility.Visible : Visibility.Collapsed;
            var count = rows.Count(r => r.Box.IsChecked == true);
            dialog.PrimaryButtonText = $"Back up ({count})";
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        foreach (var (_, box) in rows)
        {
            box.Checked += (_, _) => Update();
            box.Unchecked += (_, _) => Update();
        }
        change.Click += async (_, _) =>
        {
            var (picked, problem) = await PickFolderAsync(xamlRoot);
            parent = picked ?? parent;
            Update();
            if (problem is not null)
            {
                location.Text = problem;
            }
        };
        Update();

        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                var folder = PcBackup.NewFolder(parent, DateTime.Now);
                return await RunAsync(xamlRoot, "Backing Up...", folder, Ticked(rows), $"saved in {folder}");
            case ContentDialogResult.Secondary:
                return await ShowRestoreAsync(xamlRoot, parent);
            default:
                return null;
        }
    }

    private static async Task<ScriptResult?> ShowRestoreAsync(XamlRoot xamlRoot, string start)
    {
        var folder = PcBackup.Find(start);
        var rows = new List<(BackupPart Part, CheckBox Box)>();
        var location = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        var boxes = new StackPanel { Spacing = 10 };
        var change = new Button { Content = "Choose folder..." };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Restore from a Backup",
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Width = 430,
                    Spacing = 10,
                    Children =
                    {
                        location,
                        change,
                        boxes,
                        CreateNote("Only restore a backup you made yourself. For the tweaks, use Import profile with kaspar-profile.json from the same folder."),
                    },
                },
                MaxHeight = 380,
                Padding = new Thickness(0, 0, 14, 0),
            },
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            var count = Ticked(rows).Count;
            dialog.PrimaryButtonText = $"Restore ({count})";
            dialog.IsPrimaryButtonEnabled = count > 0;
        }
        void ShowFolder(string searched)
        {
            location.Text = folder is null ? $"No drivers, Wi-Fi networks or programs from a backup in {searched}" : $"Backup: {folder}";
            rows = (folder is null ? [] : PcBackup.ToRestore(folder)).Select(part => (part, CreateBox(part))).ToList();
            boxes.Children.Clear();
            foreach (var (_, box) in rows)
            {
                box.Checked += (_, _) => Update();
                box.Unchecked += (_, _) => Update();
                boxes.Children.Add(box);
            }
            Update();
        }
        change.Click += async (_, _) =>
        {
            var (picked, problem) = await PickFolderAsync(xamlRoot);
            if (picked is not null)
            {
                folder = PcBackup.Find(picked);
                ShowFolder(picked);
            }
            else if (problem is not null)
            {
                location.Text = problem;
            }
        };
        ShowFolder(start);

        return await dialog.ShowAsync() == ContentDialogResult.Primary && folder is not null
            ? await RunAsync(xamlRoot, "Restoring...", folder, Ticked(rows), null)
            : null;
    }

    /// <param name="saved">Said at the end if at least one part worked.</param>
    private static async Task<ScriptResult> RunAsync(
        XamlRoot xamlRoot, string title, string folder, List<BackupPart> parts, string? saved)
    {
        var progress = new RunProgressDialog(xamlRoot, title);
        var shown = progress.ShowAsync();

        List<string> done = [], failed = [];
        var needsRestart = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            progress.AddLog($"{part.Name}...", RunProgressDialog.LineStyle.Running);
            try
            {
                IProgress<string> log = new Progress<string>(line => progress.AddLog($"  {line}", RunProgressDialog.LineStyle.Running));
                var outcome = await Task.Run(() => part.Run(folder, log.Report));
                done.Add(outcome.Message);
                needsRestart |= outcome.NeedsRestart;
                progress.AddLog($"  {outcome.Message}", RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add($"{part.Name} ({ex.Message})");
                progress.AddLog($"  failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / parts.Count);
        }

        if (saved is not null && Directory.Exists(folder))
        {
            done.Add(saved);
        }
        if (needsRestart)
        {
            done.Add("restart the PC to finish");
        }
        progress.AddLog(failed.Count == 0 ? $"Done: {string.Join("; ", done.Skip(parts.Count).DefaultIfEmpty("everything worked"))}."
            : $"Done, but {failed.Count} of {parts.Count} failed.",
            failed.Count == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;

        return new ScriptResult(failed.Count == 0, string.Join("; ", failed.Concat(done)));
    }

    private static List<BackupPart> Ticked(List<(BackupPart Part, CheckBox Box)> rows) =>
        rows.Where(r => r.Box.IsChecked == true).Select(r => r.Part).ToList();

    /// <summary>Both are null if the user cancelled.</summary>
    private static async Task<(string? Folder, string? Problem)> PickFolderAsync(XamlRoot xamlRoot)
    {
        try
        {
            var picked = await new FolderPicker(xamlRoot.ContentIslandEnvironment.AppWindowId).PickSingleFolderAsync();
            return (picked?.Path, null);
        }
        catch (Exception ex)
        {
            return (null, $"The folder could not be chosen: {ex.Message}");
        }
    }

    private static TextBlock CreateNote(string text) =>
        new() { Text = text, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };

    private static CheckBox CreateBox(BackupPart part)
    {
        var box = new CheckBox
        {
            IsChecked = part.Suggested,
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = part.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    CreateNote(part.Description),
                },
            },
        };
        AutomationProperties.SetName(box, part.Name);
        return box;
    }
}
