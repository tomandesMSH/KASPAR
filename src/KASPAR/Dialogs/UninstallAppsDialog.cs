using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KASPAR.Dialogs;

/// <summary>Lists the packaged apps and removes the ones the user ticks, after asking once more.</summary>
internal static class UninstallAppsDialog
{
    private sealed record Row(AppPackage App, CheckBox Box, Grid Layout)
    {
        public bool IsChosen => Box.IsChecked == true;
    }

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var rows = new List<Row>();
        var summary = new TextBlock { Text = "Looking for apps...", TextWrapping = TextWrapping.Wrap };
        var filter = new TextBox { PlaceholderText = "Filter apps", IsEnabled = false };
        AutomationProperties.SetName(filter, "Filter apps");
        var often = Header("Often removed");
        var other = Header("Other apps");
        var list = new StackPanel { Spacing = 10 };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Uninstall Apps",
            Content = new StackPanel
            {
                Width = 430,
                Spacing = 12,
                Children =
                {
                    summary,
                    filter,
                    new ScrollViewer { Content = list, Height = 290, Padding = new Thickness(0, 0, 14, 0) },
                },
            },
            PrimaryButtonText = "Uninstall",
            IsPrimaryButtonEnabled = false,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        void UpdateButton()
        {
            // Counts the ticked apps the filter hides too, because they are removed as well.
            var chosen = rows.Count(r => r.IsChosen);
            dialog.PrimaryButtonText = chosen == 0 ? "Uninstall" : $"Uninstall ({chosen})...";
            dialog.IsPrimaryButtonEnabled = chosen > 0;
        }
        void ApplyFilter()
        {
            var text = filter.Text.Trim();
            foreach (var row in rows)
            {
                row.Layout.Visibility = Show(row.App.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                    || row.App.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase));
            }
            often.Visibility = Show(rows.Any(r => r.App.OftenRemoved && r.Layout.Visibility == Visibility.Visible));
            other.Visibility = Show(rows.Any(r => !r.App.OftenRemoved && r.Layout.Visibility == Visibility.Visible));
        }
        filter.TextChanged += (_, _) => ApplyFilter();

        async Task LoadAsync()
        {
            try
            {
                rows.AddRange((await AppPackages.ListAsync()).Select(app => CreateRow(app, UpdateButton)));
            }
            catch (Exception ex)
            {
                summary.Text = $"Could not read the list of apps: {ex.Message}";
                return;
            }

            summary.Text = rows.Count == 0
                ? "No apps that can be removed."
                : $"{rows.Count} {(rows.Count == 1 ? "app" : "apps")} can be removed. Parts of Windows and programs with their own uninstaller are not listed.";
            filter.IsEnabled = rows.Count > 0;
            foreach (var part in rows.GroupBy(r => r.App.OftenRemoved))
            {
                list.Children.Add(part.Key ? often : other);
                foreach (var row in part)
                {
                    list.Children.Add(row.Layout);
                }
            }
        }

        var loading = LoadAsync();
        var choice = await dialog.ShowAsync();
        await loading;
        var apps = rows.Where(r => r.IsChosen).Select(r => r.App).ToList();
        return choice == ContentDialogResult.Primary && await ConfirmAsync(xamlRoot, apps) is { } forEveryone
            ? await RemoveAsync(xamlRoot, apps, forEveryone)
            : null;
    }

    /// <summary>Returns whether to remove the apps for every account, or null if the user cancels.</summary>
    private static async Task<bool?> ConfirmAsync(XamlRoot xamlRoot, List<AppPackage> apps)
    {
        var everyone = new CheckBox { Content = "Remove for all accounts on this PC" };
        var affected = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.7 };
        void Describe() => affected.Text = everyone.IsChecked == true
            ? "Everybody who uses this PC loses these apps with their settings and data, and new accounts no longer get them. "
                + "Most apps can be installed again from the Microsoft Store, by each account for itself."
            : $"Their settings and data are deleted too. This affects only the account {AppPackages.UserName}. "
                + "Most apps can be installed again from the Microsoft Store.";
        everyone.Checked += (_, _) => Describe();
        everyone.Unchecked += (_, _) => Describe();
        Describe();
        var content = new StackPanel
        {
            Width = 430,
            Spacing = 12,
            Children =
            {
                new ScrollViewer
                {
                    Content = new TextBlock { Text = string.Join("\n", apps.Select(a => a.Name)), TextWrapping = TextWrapping.Wrap },
                    MaxHeight = 200,
                },
                everyone,
                affected,
            },
        };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = apps.Count == 1 ? "Uninstall this app?" : $"Uninstall these {apps.Count} apps?",
            Content = content,
            PrimaryButtonText = "Uninstall now",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? everyone.IsChecked == true : null;
    }

    private static async Task<ScriptResult> RemoveAsync(XamlRoot xamlRoot, List<AppPackage> apps, bool forEveryone)
    {
        var progress = new RunProgressDialog(xamlRoot, "Uninstalling Apps...");
        var shown = progress.ShowAsync();

        List<string> removed = [], failed = [];
        for (var i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            progress.AddLog($"Uninstalling: {app.Name}...", RunProgressDialog.LineStyle.Running);
            try
            {
                await (forEveryone ? AppPackages.RemoveForEveryoneAsync(app) : AppPackages.RemoveAsync(app));
                removed.Add(app.Name);
                progress.AddLog($"  {app.Name} - uninstalled", RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add(app.Name);
                progress.AddLog($"  {app.Name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
            progress.SetProgress((i + 1) * 100 / apps.Count);
        }

        var message = string.Join("; ", new[] { (forEveryone ? "uninstalled for all accounts" : "uninstalled", removed), ("could not uninstall", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}"));
        progress.AddLog($"Done: {removed.Count} uninstalled, {failed.Count} failed.",
            failed.Count == 0 ? RunProgressDialog.LineStyle.Done : RunProgressDialog.LineStyle.Error);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;
        return new ScriptResult(failed.Count == 0, message);
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private static TextBlock Header(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 6, 0, 0) };

    private static Row CreateRow(AppPackage app, Action changed)
    {
        var box = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, app.Name);
        box.Checked += (_, _) => changed();
        box.Unchecked += (_, _) => changed();

        var icon = new Image { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        _ = LoadLogoAsync(app, icon);
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = app.Name,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock { Text = app.Publisher, FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        ToolTipService.SetToolTip(text, app.Id);
        Grid.SetColumn(icon, 1);
        Grid.SetColumn(text, 2);
        return new Row(app, box, new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = GridLength.Auto },
                new ColumnDefinition { Width = new GridLength(28) },
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            },
            Children = { box, icon, text },
        });
    }

    /// <summary>An app without a readable icon just keeps an empty space.</summary>
    private static async Task LoadLogoAsync(AppPackage app, Image icon)
    {
        try
        {
            if (app.Logo is not null && await app.Logo() is { } stream)
            {
                using (stream)
                {
                    var bitmap = new BitmapImage();
                    await bitmap.SetSourceAsync(stream);
                    icon.Source = bitmap;
                }
            }
        }
        catch (Exception)
        {
        }
    }
}
