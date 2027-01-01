using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Replaces PowerPlan.exe's console menu with switch/create/delete dialogs.</summary>
internal static class PowerPlanDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var action = await ShowActionPickerAsync(xamlRoot);
        if (action is null)
        {
            return null;
        }

        return action switch
        {
            Action.Switch => await ShowSwitchDialogAsync(xamlRoot),
            Action.Create => await ShowCreateDialogAsync(xamlRoot),
            Action.Delete => await ShowDeleteDialogAsync(xamlRoot),
            _ => await ShowRestoreDialogAsync(xamlRoot),
        };
    }

    private enum Action
    {
        Switch,
        Create,
        Delete,
        Restore,
    }

    private static async Task<Action?> ShowActionPickerAsync(XamlRoot xamlRoot)
    {
        var options = new RadioButtons
        {
            ItemsSource = new[] { "Switch to another power plan", "Create a new power plan", "Delete a power plan", "Bring back a plan of Windows" },
            SelectedIndex = 0,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Power Plan Manager",
            Content = new StackPanel { Width = 360, Children = { options } },
            PrimaryButtonText = "Continue",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        return (Action)options.SelectedIndex;
    }

    private static async Task<ScriptResult?> ShowCreateDialogAsync(XamlRoot xamlRoot)
    {
        var baseBox = new ComboBox
        {
            Header = "Base plan",
            ItemsSource = new[] { "Power saving", "Balanced", "Maximum performance", "Ultra performance" },
            SelectedIndex = 1,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var nameBox = new TextBox { Header = "Name for the new plan" };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Create a Power Plan",
            Content = new StackPanel { Width = 360, Spacing = 12, Children = { baseBox, nameBox } },
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                args.Cancel = true;
                nameBox.Header = "Name for the new plan (required)";
            }
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        var basePlan = baseBox.SelectedIndex switch
        {
            0 => BasePowerPlan.PowerSaver,
            1 => BasePowerPlan.Balanced,
            2 => BasePowerPlan.HighPerformance,
            _ => BasePowerPlan.UltimatePerformance,
        };

        try
        {
            PowerPlanManager.CreateFromBase(basePlan, nameBox.Text.Trim());
            return new ScriptResult(true, $"\"{nameBox.Text.Trim()}\" was created and set as the active plan.");
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
    }

    private static async Task<ScriptResult?> ShowSwitchDialogAsync(XamlRoot xamlRoot)
    {
        try
        {
            if (await PickInactivePlanAsync(xamlRoot, "Switch Power Plan", "Plan to use", "Switch", ContentDialogButton.Primary) is not { } plan)
            {
                return null;
            }
            PowerPlanManager.Switch(plan.Guid);
            return new ScriptResult(true, $"\"{plan.Name}\" is now the active plan.");
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
    }

    private static async Task<ScriptResult?> ShowDeleteDialogAsync(XamlRoot xamlRoot)
    {
        try
        {
            if (await PickInactivePlanAsync(xamlRoot, "Delete a Power Plan", "Plan to delete", "Delete", ContentDialogButton.Close) is not { } plan)
            {
                return null;
            }
            PowerPlanManager.Delete(plan, OriginalValueStore.Default, PowerPlanManager.Delete);
            return new ScriptResult(true, $"\"{plan.Name}\" was deleted."
                + (PowerPlanManager.IsBuiltIn(plan.Guid) ? " The Power Plan Manager can bring it back." : ""));
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
    }

    private static async Task<ScriptResult?> ShowRestoreDialogAsync(XamlRoot xamlRoot)
    {
        try
        {
            var missing = PowerPlanManager.Missing(PowerPlanManager.List());
            if (missing.Count == 0)
            {
                return new ScriptResult(true, "All plans of Windows are there already.");
            }

            var planBox = new ComboBox
            {
                Header = "Plan to bring back",
                ItemsSource = missing.Select(PowerPlanManager.NameOf).ToList(),
                SelectedIndex = 0,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            var dialog = new ContentDialog
            {
                XamlRoot = xamlRoot,
                Title = "Bring Back a Plan of Windows",
                Content = new StackPanel
                {
                    Width = 360,
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "It comes back with its original settings, and the active plan stays the same. Some laptops only support Balanced.",
                            TextWrapping = TextWrapping.Wrap,
                            Opacity = 0.7,
                        },
                        planBox,
                    },
                },
                PrimaryButtonText = "Bring back",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return null;
            }

            var plan = missing[planBox.SelectedIndex];
            PowerPlanManager.RestoreDeleted(plan, OriginalValueStore.Default, PowerPlanManager.List, PowerPlanManager.Restore);
            return new ScriptResult(true, $"\"{PowerPlanManager.NameOf(plan)}\" is back.");
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
    }

    /// <summary>Lets the user pick one of the plans that are not active: the active one can be neither switched to nor deleted.
    /// Returns null if the user cancelled.</summary>
    private static async Task<PowerPlanInfo?> PickInactivePlanAsync(
        XamlRoot xamlRoot, string title, string header, string buttonText, ContentDialogButton defaultButton)
    {
        var plans = PowerPlanManager.List();
        var inactive = plans.Where(p => !p.IsActive).ToList();
        if (inactive.Count == 0)
        {
            throw new InvalidOperationException("The active power plan is the only one on this PC. Create another one first.");
        }

        var planBox = new ComboBox
        {
            Header = header,
            ItemsSource = inactive.Select(p => p.Name).ToList(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var active = plans.Where(p => p.IsActive).Select(p => p.Name).FirstOrDefault() ?? "unknown";

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new StackPanel
            {
                Width = 360,
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"Active plan: {active}",
                        TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                        Opacity = 0.7,
                    },
                    planBox,
                },
            },
            PrimaryButtonText = buttonText,
            CloseButtonText = "Cancel",
            DefaultButton = defaultButton,
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary ? inactive[planBox.SelectedIndex] : null;
    }
}
