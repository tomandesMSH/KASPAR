using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists what programs added to the right-click menu, each with a switch. Nothing changes until Save.</summary>
internal static class ContextMenuDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        IReadOnlyList<ContextMenuItem> items;
        try
        {
            items = await ContextMenuItems.ListAsync();
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }

        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { summary } };
        var switches = new List<(ContextMenuItem Item, ToggleSwitch Switch)>();
        foreach (var item in items)
        {
            var toggle = StartupAppsDialog.CreateSwitch(item.Name, item.Shown);
            switches.Add((item, toggle));
            content.Children.Add(StartupAppsDialog.Row(item.Name, item.Detail, item.Program, toggle));
        }

        var restart = new CheckBox { Content = "Restart Explorer now. Open folder windows are closed" };
        var layout = new StackPanel
        {
            Spacing = 12,
            Children = { new ScrollViewer { Content = content, MaxHeight = 320, Padding = new Thickness(0, 0, 14, 0) } },
        };
        if (items.Count > 0)
        {
            layout.Children.Add(restart);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Right-Click Menu Items",
            Content = layout,
            PrimaryButtonText = items.Count > 0 ? "Save" : "",
            CloseButtonText = items.Count > 0 ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            summary.Text = items.Count == 0
                ? "No program added anything to the right-click menu."
                : $"{switches.Count(s => s.Switch.IsOn)} of {items.Count} entries that programs added are shown. "
                    + "Items of Windows and those for single file types are not listed.";
            dialog.IsPrimaryButtonEnabled = switches.Any(s => s.Switch.IsOn != s.Item.Shown);
        }
        foreach (var (_, toggle) in switches)
        {
            toggle.Toggled += (_, _) => Update();
        }
        Update();

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await SaveAsync(
                switches.Where(s => s.Switch.IsOn != s.Item.Shown).Select(s => (s.Item, s.Switch.IsOn)).ToList(),
                restart.IsChecked == true)
            : null;
    }

    private static async Task<ScriptResult> SaveAsync(List<(ContextMenuItem Item, bool Show)> changes, bool restart)
    {
        List<string> shown = [], hidden = [], failed = [];
        var needsRestart = false;
        foreach (var (item, show) in changes)
        {
            try
            {
                ContextMenuItems.SetShown(item, show);
                (show ? shown : hidden).Add(item.Name);
                // Explorer reads the list of blocked classes only once.
                needsRestart |= item.Classes.Count > 0;
            }
            catch (Exception ex)
            {
                failed.Add($"{item.Name} ({ex.Message})");
            }
        }

        var message = string.Join("; ", new[] { ("hidden", hidden), ("shown", shown), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}"));
        if (needsRestart && !restart)
        {
            message += ". Restart Explorer or sign in again to see it";
        }
        else if (needsRestart)
        {
            var result = await ScriptRunner.RunTweakAsync(TweakLibrary.RestartExplorer);
            if (!result.Success || result.Note is not null)
            {
                message += $". {result.Message}";
            }
        }
        return new ScriptResult(failed.Count == 0, message);
    }
}
