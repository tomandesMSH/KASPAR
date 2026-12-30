using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Pauses and resumes Windows Update and keeps Windows on its current version.</summary>
internal static class WindowsUpdatesDialog
{
    /// <param name="Change">What Apply does to the pause and says about it; null leaves the pause as it is.</param>
    private sealed record Choice(string Name, string? Description, Func<string>? Change);

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var registry = new SystemRegistry();
        DateTimeOffset? pausedUntil;
        WindowsVersion? installed;
        string? lockedRelease;
        try
        {
            pausedUntil = WindowsUpdates.PausedUntil(registry, DateTimeOffset.Now);
            installed = WindowsUpdates.Installed(registry, WindowsBuild.Number);
            lockedRelease = WindowsUpdates.LockedRelease(registry);
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }

        var choices = Choices(registry, pausedUntil);
        var buttons = choices.Select(CreateButton).ToList();
        buttons[0].IsChecked = true;

        var content = new StackPanel { Width = 430, Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = "While updates are paused, Windows gets no security fixes either. When the pause ends, it installs what it missed.",
            TextWrapping = TextWrapping.Wrap,
        });
        buttons.ForEach(content.Children.Add);

        var isLocked = installed is not null && lockedRelease == installed.Release;
        var stay = new CheckBox { IsChecked = isLocked, Margin = new Thickness(0, 8, 0, 0) };
        if (installed is not null)
        {
            stay.Content = WithDescription($"Stay on {installed}",
                "Monthly updates still come, but not the next yearly version, for as long as Microsoft supports this one. "
                + "Made for Windows Pro; Windows Home may ignore it."
                + (lockedRelease is null || isLocked ? "" : $" At the moment a policy asks for {lockedRelease}."));
            AutomationProperties.SetName(stay, $"Stay on {installed}");
            content.Children.Add(stay);
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Windows Updates",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        Choice Chosen() => choices[Math.Max(0, buttons.FindIndex(b => b.IsChecked == true))];
        void Update() => dialog.IsPrimaryButtonEnabled = Chosen().Change is not null || stay.IsChecked != isLocked;
        buttons.ForEach(b => b.Checked += (_, _) => Update());
        stay.Checked += (_, _) => Update();
        stay.Unchecked += (_, _) => Update();
        Update();

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return null;
        }

        var done = new List<string>();
        try
        {
            if (Chosen().Change is { } change)
            {
                done.Add(change());
            }
            if (installed is not null && stay.IsChecked != isLocked)
            {
                if (isLocked)
                {
                    WindowsUpdates.Unlock(installed, registry, OriginalValueStore.Default);
                    done.Add("Windows may move to a newer version again");
                }
                else
                {
                    WindowsUpdates.Lock(installed, registry, OriginalValueStore.Default);
                    done.Add($"Windows stays on {installed}");
                }
            }
            return new ScriptResult(true, string.Join("; ", done));
        }
        catch (Exception ex)
        {
            var reason = ex is UnauthorizedAccessException or System.Security.SecurityException
                ? "access denied - run KASPAR as administrator"
                : ex.Message;
            return new ScriptResult(false, string.Join("; ", done.Append(reason)));
        }
    }

    private static List<Choice> Choices(SystemRegistry registry, DateTimeOffset? pausedUntil)
    {
        List<Choice> choices = pausedUntil is { } until
            ?
            [
                new($"Paused until {Format(until)}", "Leave it as it is", null),
                new("Resume updates", "Windows looks for updates again", () =>
                {
                    WindowsUpdates.Resume(registry);
                    return "updates are no longer paused";
                }),
            ]
            : [new("Not paused", "Windows installs updates as usual", null)];

        Choice PauseFor(string length, Func<DateTimeOffset, DateTimeOffset> end, string? description = null) =>
            new($"Pause for {length}", description, () =>
            {
                var now = DateTimeOffset.Now;
                WindowsUpdates.Pause(registry, now, end(now));
                return $"updates are paused until {Format(end(now))}";
            });
        choices.Add(PauseFor("1 week", now => now.AddDays(7)));
        choices.Add(PauseFor("2 weeks", now => now.AddDays(14)));
        choices.Add(PauseFor("5 weeks", now => now.AddDays(35), "The longest pause Windows offers itself"));
        choices.Add(PauseFor("3 months", now => now.AddMonths(3), "Longer than Windows offers, so it may shorten or end it"));
        return choices;
    }

    private static string Format(DateTimeOffset time) => time.ToLocalTime().ToString("d MMMM yyyy");

    private static RadioButton CreateButton(Choice choice)
    {
        var button = new RadioButton { GroupName = "WindowsUpdates", Content = WithDescription(choice.Name, choice.Description) };
        AutomationProperties.SetName(button, choice.Name);
        return button;
    }

    private static StackPanel WithDescription(string name, string? description)
    {
        var panel = new StackPanel
        {
            Children = { new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap } },
        };
        if (description is not null)
        {
            panel.Children.Add(new TextBlock { Text = description, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        }
        return panel;
    }
}
