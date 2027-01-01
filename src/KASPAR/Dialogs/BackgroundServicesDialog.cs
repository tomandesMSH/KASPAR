using KASPAR.Models;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Lists services of Windows that not everybody needs, each with a switch. Nothing changes until Save.</summary>
internal static class BackgroundServicesDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        IReadOnlyList<ServiceState> services;
        try
        {
            services = WindowsServices.List();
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
                new TextBlock
                {
                    Text = "These run in the background or start when something needs them. Turn off what you do not use. "
                        + "Turning one on again brings back how it started before.",
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Background Services",
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        var rows = new List<(ServiceState State, ToggleSwitch Switch)>();
        foreach (var state in services)
        {
            var service = state.Service;
            var toggle = StartupAppsDialog.CreateSwitch(service.Name, state.IsOn);
            rows.Add((state, toggle));
            toggle.Toggled += (_, _) => dialog.IsPrimaryButtonEnabled = rows.Any(r => r.Switch.IsOn != r.State.IsOn);
            content.Children.Add(StartupAppsDialog.Row(service.Name, service.Description,
                $"{service.Description}\nIn Windows: {string.Join(", ", service.Ids.Select(i => i.Id))}", toggle));
        }

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }
        return await WindowsFeaturesDialog.SaveAsync(xamlRoot, "Changing Background Services...", rows
            .Where(r => r.Switch.IsOn != r.State.IsOn)
            .Select(r => new WindowsFeaturesDialog.Change(r.State.Service.Name, r.Switch.IsOn, (on, _) => WindowsServices.Set(r.State.Service, on)))
            .ToList());
    }
}
