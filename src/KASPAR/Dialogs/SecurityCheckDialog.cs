using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static KASPAR.Dialogs.DrivesDialog;

namespace KASPAR.Dialogs;

/// <summary>Shows how well the PC is protected, with a switch for everything KASPAR can make safer. Nothing changes until Save.</summary>
internal static class SecurityCheckDialog
{
    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        var intro = new TextBlock { Text = "Checking how this PC is protected...", TextWrapping = TextWrapping.Wrap };
        var loading = new ProgressBar { IsIndeterminate = true };
        var content = new StackPanel { Width = 430, Spacing = 12, Children = { intro, loading } };
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Security Check",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Save",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
        };

        var switches = new List<(ToggleSwitch Switch, SecurityFinding Finding, SecurityFix Fix)>();
        void Add(SecurityFinding finding)
        {
            var text = Row(finding.Level == SecurityLevel.Problem ? $"\u26A0 {finding.Name}" : finding.Name, finding.Detail);
            if (finding.Fix is not { } fix)
            {
                content.Children.Add(text);
                return;
            }
            var toggle = StartupAppsDialog.CreateSwitch(finding.Name, fix.IsOn);
            toggle.Toggled += (_, _) => dialog.IsPrimaryButtonEnabled = switches.Any(s => s.Switch.IsOn != s.Fix.IsOn);
            switches.Add((toggle, finding, fix));
            Grid.SetColumn(toggle, 1);
            content.Children.Add(new Grid
            {
                ColumnSpacing = 12,
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                    new ColumnDefinition { Width = GridLength.Auto },
                },
                Children = { text, toggle },
            });
        }

        async Task LoadAsync()
        {
            try
            {
                var parts = await Task.Run(SecurityCheck.Read);
                var problems = parts.SelectMany(p => p.Findings).Count(f => f.Level == SecurityLevel.Problem);
                intro.Text = (problems switch
                {
                    0 => "No problem found. This does not replace a virus scan.",
                    1 => "One thing needs your attention, marked with \u26A0.",
                    _ => $"{problems} things need your attention, marked with \u26A0.",
                }) + " What you turn off here is gone from the list next time.";
                foreach (var part in parts)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = part.Title,
                        FontSize = 16,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Margin = new Thickness(0, 8, 0, 0),
                    });
                    foreach (var finding in part.Findings)
                    {
                        Add(finding);
                    }
                }
            }
            catch (Exception ex)
            {
                intro.Text = ex.Message;
            }
            var open = new HyperlinkButton { Content = "Open Windows Security", Padding = new Thickness(0) };
            open.Click += (_, _) => DocsLauncher.OpenExternal("windowsdefender:");
            content.Children.Add(open);
            loading.Visibility = Visibility.Collapsed;
        }

        _ = LoadAsync();
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? await WindowsFeaturesDialog.SaveAsync(xamlRoot, "Making this PC safer...", switches
                .Where(s => s.Switch.IsOn != s.Fix.IsOn)
                .Select(s => new WindowsFeaturesDialog.Change(s.Finding.Name, s.Switch.IsOn, (_, _) =>
                {
                    s.Fix.Run();
                    return s.Fix.NeedsRestart;
                }))
                .ToList())
            : null;
    }
}
