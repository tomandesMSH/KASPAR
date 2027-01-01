using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static KASPAR.Dialogs.DrivesDialog;

namespace KASPAR.Dialogs;

/// <summary>Shows why the PC does not sleep or wakes up by itself, with switches for what may wake it. Nothing changes until Save.</summary>
internal static class SleepBatteryDialog
{
    private const int MaxCauses = 8;

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var loading = new ProgressBar { IsIndeterminate = true };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { loading } };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Sleep & Battery",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Save",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        var switches = new List<(ToggleSwitch Switch, bool WasOn, WindowsFeaturesDialog.Change Change)>();
        void AddSwitch(string name, string detail, bool isOn, Action<bool> set)
        {
            var toggle = StartupAppsDialog.CreateSwitch(name, isOn);
            switches.Add((toggle, isOn, new WindowsFeaturesDialog.Change(name, !isOn, (on, _) =>
            {
                set(on);
                return false;
            })));
            toggle.Toggled += (_, _) => dialog.IsPrimaryButtonEnabled = switches.Any(s => s.Switch.IsOn != s.WasOn);
            content.Children.Add(StartupAppsDialog.Row(name, detail, name, toggle));
        }

        // One part that Windows does not answer must not hide the others.
        async Task AddPartAsync<T>(string? title, Func<T> read, Action<T> show)
        {
            var heading = title is null ? null : Heading(title);
            try
            {
                var answer = await Task.Run(read);
                if (heading is not null)
                {
                    content.Children.Add(heading);
                }
                show(answer);
            }
            catch (Exception ex)
            {
                content.Children.Add(Note(ex.Message));
            }
        }

        async Task LoadAsync()
        {
            await AddPartAsync(null, Batteries.List, batteries =>
            {
                foreach (var battery in batteries)
                {
                    content.Children.Add(Row("Battery", battery.Condition));
                }
            });
            await AddPartAsync("Keeps the PC awake right now", SleepWake.Blockers, blockers =>
            {
                foreach (var blocker in blockers)
                {
                    content.Children.Add(Row(blocker.Name, blocker.Effect, blocker.Reason ?? ""));
                }
                content.Children.Add(Note(blockers.Count == 0
                    ? "Nothing. If the PC does not sleep later, open this again at that time."
                    : "Close the program, or stop what it plays or downloads, and the PC can sleep again."));
            });
            await AddPartAsync($"Woke the PC in the last {CrashHistory.Days} days", SleepWake.Causes, causes =>
            {
                foreach (var cause in causes.Take(MaxCauses))
                {
                    content.Children.Add(Row(cause.Title, cause.When, cause.Kind == WakeKind.Timer ? "Set by a program or a scheduled task" : ""));
                }
                if (causes.Count > MaxCauses)
                {
                    content.Children.Add(Note($"And {causes.Count - MaxCauses} more that did so less often."));
                }
                if (causes.Count == 0)
                {
                    content.Children.Add(Note("Windows recorded nothing. Many newer laptops do not record this, because their sleep works differently."));
                }
            });
            await AddPartAsync("May wake the PC", SleepWake.Timers, timers =>
            {
                content.Children.Add(Note("Turn off what should not. The power button always works. "
                    + "With a network card off, the PC can no longer be started over the network."));
                AddSwitch("Timers of programs and tasks", timers switch
                {
                    { IsOn: false } => "Not in the power plan in use",
                    { PluggedIn: 1 } or { OnBattery: 1 } => "For example updates and backups at night",
                    _ => "Only important ones, such as a restart for updates",
                }, timers.IsOn, SleepWake.SetTimers);
            });
            await AddPartAsync(null, SleepWake.Devices, devices =>
            {
                foreach (var device in devices)
                {
                    AddSwitch(device.Name, "Device", device.CanWake, on =>
                        SleepWake.SetDevice(device, on, OriginalValueStore.Default, SleepWake.SetDevice));
                }
                if (devices.Count == 0)
                {
                    content.Children.Add(Note("This PC has no devices for which Windows lets you choose."));
                }
            });
            loading.Visibility = Visibility.Collapsed;
        }

        // The event log takes some seconds, so the window opens before the answers are there.
        _ = LoadAsync();
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await WindowsFeaturesDialog.SaveAsync(xamlRoot, "Changing what may wake the PC...",
                switches.Where(s => s.Switch.IsOn != s.WasOn).Select(s => s.Change).ToList())
            : null;
    }
}
