using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KASPAR.Dialogs;

/// <summary>Shows exactly what a tweak changes on this PC and offers to run or revert just this one.</summary>
internal static class TweakDetailsDialog
{
    public enum Choice
    {
        Close,
        Run,
        Revert,
    }

    public static async Task<Choice> ShowAsync(XamlRoot xamlRoot, ScriptDefinition script, IRegistryReader reader)
    {
        var state = script.GetState(reader);
        var content = new StackPanel { Width = 430, Spacing = 12 };
        content.Children.Add(Text(script.Description));
        if (script.Detect is not null)
        {
            content.Children.Add(Text($"Current state: {state}"));
        }

        var supported = script.IsSupportedOn(WindowsBuild.Number);
        if (!supported)
        {
            content.Children.Add(Text($"Does nothing on this PC: it needs {script.RequiredWindows} (build {script.MinBuild}) or newer, "
                + $"and this is build {WindowsBuild.Number}."));
        }

        if (script.RegistryValues is { } values)
        {
            foreach (var key in values.Describe(reader, OriginalValueStore.Default).GroupBy(c => c.Key))
            {
                var section = new StackPanel { Spacing = 6 };
                var path = Text(key.Key, opacity: 0.7);
                path.FontFamily = new FontFamily("Consolas");
                path.FontSize = 11;
                section.Children.Add(path);
                foreach (var change in key)
                {
                    var name = Text(change.Name);
                    name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    section.Children.Add(name);
                    section.Children.Add(Text($"Now: {change.Now}\nWhen on: {change.WhenOn}\nAfter revert: {change.AfterRevert}"));
                }
                content.Children.Add(section);
            }
        }
        else
        {
            content.Children.Add(Text(script.Interactive
                ? "Opens its own window, where you choose what to change."
                : "Runs once and does not change the registry.", opacity: 0.7));
        }
        if (script.NeedsRestart)
        {
            content.Children.Add(Text("Restart the PC after a change to see it.", opacity: 0.7));
        }

        var primary = state == TweakState.On && script.Revert is not null ? Choice.Revert : Choice.Run;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = script.Name,
            Content = new ScrollViewer { Content = content, MaxHeight = 360, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = primary == Choice.Revert ? "Revert" : !supported ? "" : script.Interactive ? "Open" : "Run",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary ? primary : Choice.Close;
    }

    /// <summary>Selectable, so a path can be copied into the Registry Editor.</summary>
    private static TextBlock Text(string text, double opacity = 1) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = true,
        Opacity = opacity,
    };
}
