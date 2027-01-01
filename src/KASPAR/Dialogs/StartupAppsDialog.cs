using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists the programs that start with Windows, each with a switch. Nothing changes until Save.</summary>
internal static class StartupAppsDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        IReadOnlyList<StartupApp> apps;
        try
        {
            // Asking Windows for the names of packaged apps can take a moment.
            apps = await Task.Run(StartupApps.List);
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }

        var summary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { summary } };
        var switches = new List<(StartupApp App, ToggleSwitch Switch)>();
        foreach (var app in apps)
        {
            var toggle = CreateSwitch(app.Name, app.Enabled);
            switches.Add((app, toggle));
            content.Children.Add(Row(app.Name, StartupApps.Describe(app) ?? app.Command, app.Command, toggle));
        }

        var settings = new HyperlinkButton { Content = "Open startup apps in Windows Settings", Padding = new Thickness(0) };
        settings.Click += (_, _) => DocsLauncher.OpenExternal("ms-settings:startupapps");
        content.Children.Add(settings);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Startup Apps",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = apps.Count > 0 ? "Save" : "",
            CloseButtonText = apps.Count > 0 ? "Cancel" : "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        void Update()
        {
            var changes = switches.Count(s => s.Switch.IsOn != s.App.Enabled);
            summary.Text = apps.Count == 0
                ? "No programs start with Windows."
                : $"{switches.Count(s => s.Switch.IsOn)} of {apps.Count} programs start with Windows. Turning one off does not uninstall it.";
            dialog.IsPrimaryButtonEnabled = changes > 0;
        }
        foreach (var (_, toggle) in switches)
        {
            toggle.Toggled += (_, _) => Update();
        }
        Update();

        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? Save(switches.Where(s => s.Switch.IsOn != s.App.Enabled).Select(s => (s.App, s.Switch.IsOn)))
            : null;
    }

    internal static ToggleSwitch CreateSwitch(string name, bool isOn)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "On",
            OffContent = "Off",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(toggle, name);
        return toggle;
    }

    /// <summary>A name with a smaller line below it and a switch on the right.</summary>
    /// <param name="command">Shown as a tooltip, unless it is empty.</param>
    internal static Grid Row(string name, string detail, string command, ToggleSwitch toggle)
    {
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = name,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
                new TextBlock
                {
                    Text = detail,
                    FontSize = 12,
                    Opacity = 0.7,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            },
        };
        ToolTipService.SetToolTip(text, command.Length > 0 ? command : null);
        Grid.SetColumn(toggle, 1);
        return new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { text, toggle },
        };
    }

    private static ScriptResult Save(IEnumerable<(StartupApp App, bool On)> changes)
    {
        List<string> on = [], off = [], failed = [];
        foreach (var (app, enable) in changes)
        {
            try
            {
                StartupApps.SetEnabled(app, enable);
                (enable ? on : off).Add(app.Name);
            }
            catch (Exception ex)
            {
                failed.Add($"{app.Name} ({ex.Message})");
            }
        }

        var parts = new[] { ("turned off", off), ("turned on", on), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts));
    }
}
