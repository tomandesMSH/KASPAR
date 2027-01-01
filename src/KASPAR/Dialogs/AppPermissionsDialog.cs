using System.Globalization;
using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists who may use the camera, the microphone and the location, each with a switch. Nothing changes until Save.</summary>
internal static class AppPermissionsDialog
{
    /// <summary>Windows remembers desktop programs for a long time, and the latest ones are what matters.</summary>
    private const int MaxPrograms = 6;

    /// <param name="Label">For the status line, for example "Camera for all apps".</param>
    private sealed record Row(PermissionSwitch Item, string Label, ToggleSwitch Switch)
    {
        public bool IsChanged => Switch.IsOn != Item.Allowed;
    }

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        IReadOnlyList<AppPermission> permissions;
        try
        {
            // Asking Windows for the names of packaged apps can take a moment.
            permissions = await Task.Run(AppPermissions.List);
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }

        var content = new StackPanel
        {
            Width = 430,
            Spacing = 12,
            Children =
            {
                Text("Choose who may use your camera, microphone and location. An app that is open may keep its access until you close it."),
            },
        };
        var rows = new List<Row>();
        foreach (var permission in permissions)
        {
            AddSection(content, rows, permission);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "App Permissions",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };
        foreach (var row in rows)
        {
            row.Switch.Toggled += (_, _) => dialog.IsPrimaryButtonEnabled = rows.Any(r => r.IsChanged);
        }

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? Save(rows.Where(r => r.IsChanged).Select(r => (r.Item, r.Label, r.Switch.IsOn)))
            : null;
    }

    private static void AddSection(StackPanel content, List<Row> rows, AppPermission permission)
    {
        content.Children.Add(new TextBlock
        {
            Text = permission.Name,
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 0),
        });
        if (permission.Lock != PermissionLock.None)
        {
            content.Children.Add(Text(permission.Lock == PermissionLock.Policy
                ? "A policy decides this, so it cannot be changed here."
                : "Turned off for everybody on this PC. Turn it on in Windows Settings first."));
        }

        Row Add(PermissionSwitch item, string label, string detail)
        {
            var toggle = StartupAppsDialog.CreateSwitch($"{permission.Name}: {item.Name}", item.Allowed);
            toggle.IsEnabled = permission.Lock == PermissionLock.None;
            content.Children.Add(StartupAppsDialog.Row(item.Name, detail, "", toggle));
            var row = new Row(item, $"{permission.Name} for {label}", toggle);
            rows.Add(row);
            return row;
        }

        var allApps = Add(permission.AllApps, "all apps", "Off blocks everything below too");
        var single = new List<Row>();
        if (permission.DesktopPrograms is { } desktop)
        {
            single.Add(Add(desktop, "desktop programs", "Windows has one switch for all of them together"));
        }
        if (permission.Programs.Count > 0)
        {
            var used = Text("Used by: " + string.Join(", ",
                permission.Programs.Take(MaxPrograms).Select(p => $"{p.Name} ({When(p.LastUsed)})"))
                + (permission.Programs.Count > MaxPrograms ? $" and {permission.Programs.Count - MaxPrograms} more" : ""));
            used.FontSize = 12;
            used.Opacity = 0.7;
            ToolTipService.SetToolTip(used, string.Join("\n", permission.Programs.Take(MaxPrograms).Select(p => p.Path)));
            content.Children.Add(used);
        }
        foreach (var app in permission.Apps)
        {
            single.Add(Add(app, app.Name, app.LastUsed is { } use ? $"Store app - used: {When(use)}" : "Store app - never used it"));
        }

        if (permission.Lock == PermissionLock.None)
        {
            void Update() => single.ForEach(r => r.Switch.IsEnabled = allApps.Switch.IsOn);
            allApps.Switch.Toggled += (_, _) => Update();
            Update();
        }

        var settings = new HyperlinkButton { Content = $"Open {permission.Name.ToLowerInvariant()} in Windows Settings", Padding = new Thickness(0) };
        settings.Click += (_, _) => DocsLauncher.OpenExternal(permission.SettingsPage);
        content.Children.Add(settings);
    }

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static string When(LastUse use) =>
        use.Stopped is null ? "now" : use.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static ScriptResult Save(IEnumerable<(PermissionSwitch Item, string Label, bool On)> changes)
    {
        List<string> on = [], off = [], failed = [];
        foreach (var (item, label, allow) in changes)
        {
            try
            {
                AppPermissions.SetAllowed(item, label, allow);
                (allow ? on : off).Add(label);
            }
            catch (Exception ex)
            {
                failed.Add($"{label} ({ex.Message})");
            }
        }

        var parts = new[] { ("turned off", off), ("turned on", on), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts));
    }
}
