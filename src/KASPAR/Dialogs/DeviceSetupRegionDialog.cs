using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Replaces DeviceSetupRegion.exe's console menu with a searchable country picker.</summary>
internal static class DeviceSetupRegionDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        CountryRegion? selected = null;

        var searchBox = new AutoSuggestBox
        {
            Header = "Country",
            PlaceholderText = "Start typing a country name...",
            TextMemberPath = nameof(CountryRegion.Name),
        };

        searchBox.TextChanged += (sender, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            {
                return;
            }

            selected = null;
            var query = sender.Text.Trim();
            sender.ItemsSource = query.Length == 0
                ? Array.Empty<CountryRegion>()
                : CountryRegions.Search(query).Take(15).ToList();
        };

        searchBox.SuggestionChosen += (sender, args) =>
        {
            if (args.SelectedItem is CountryRegion country)
            {
                selected = country;
            }
        };

        var registry = new SystemRegistryReader();
        var current = DeviceSetupRegionManager.Current(registry);
        var earlier = DeviceSetupRegionManager.Earlier(registry, OriginalValueStore.Default);
        var content = new StackPanel { Width = 360, Spacing = 12 };
        if (current is { } now)
        {
            content.Children.Add(new TextBlock { Text = $"Region now: {now.Name}", TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        }
        content.Children.Add(searchBox);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Device Setup Region",
            Content = content,
            PrimaryButtonText = "Apply",
            SecondaryButtonText = earlier is { } before ? $"Back to {before.Name}" : "",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (selected is null)
            {
                args.Cancel = true;
                searchBox.Header = "Country (pick one from the suggestions)";
            }
        };

        var choice = await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => selected,
            ContentDialogResult.Secondary => earlier,
            _ => null,
        };
        if (choice is not { } country)
        {
            return null;
        }

        try
        {
            return DeviceSetupRegionManager.Apply(country)
                ? new ScriptResult(true, $"Region set to {country.Name}. Some apps may need a sign-out/restart to see it.")
                : new ScriptResult(false, $"only your user region was set to {country.Name}. Run KASPAR as administrator to change the device setup region.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new ScriptResult(false, "Access denied - run KASPAR as administrator.");
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
    }
}
