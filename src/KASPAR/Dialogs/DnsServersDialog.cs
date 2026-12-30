using KASPAR.Models;
using KASPAR.Services;
using KASPAR.Services.Tweaks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KASPAR.Dialogs;

/// <summary>Switches the DNS servers of the connected network adapters to a well-known provider and back.</summary>
internal static class DnsServersDialog
{
    /// <param name="For">The servers this choice means for an adapter.</param>
    private sealed record Choice(string Name, string Description, DnsProvider? Provider, Func<DnsAdapter, DnsSetting> For);

    public static async Task<ScriptResult?> ShowAsync(XamlRoot xamlRoot)
    {
        IReadOnlyList<DnsAdapter> adapters;
        List<Choice> choices;
        try
        {
            adapters = await Task.Run(DnsServers.ConnectedAdapters);
            choices = Choices(adapters);
        }
        catch (Exception ex)
        {
            return new ScriptResult(false, ex.Message);
        }
        if (adapters.Count == 0)
        {
            return new ScriptResult(false, "No connected network was found.");
        }

        var content = new StackPanel { Width = 430, Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = "DNS servers turn names like example.com into addresses. Whoever runs them can see which sites this PC looks up.",
            TextWrapping = TextWrapping.Wrap,
        });
        content.Children.Add(new TextBlock
        {
            Text = string.Join("\n", adapters.Select(a => $"{a.Name} now: {Describe(a)}")),
            FontSize = 12,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });

        var rows = choices.Select(c => (Choice: c, Button: CreateButton(c), Speed: new TextBlock
        {
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        })).ToList();
        foreach (var row in rows)
        {
            // Ticked only if it is what every adapter uses.
            row.Button.IsChecked = adapters.All(a => IsCurrent(row.Choice, a));
        }

        var compare = new Button { Content = "Compare speed" };
        ToolTipService.SetToolTip(compare, "Asks every provider for the address of example.com. Nothing is changed.");
        compare.Click += async (_, _) =>
        {
            compare.IsEnabled = false;
            await Task.WhenAll(rows.Where(r => r.Choice.Provider is not null).Select(async row =>
            {
                row.Speed.Text = "...";
                var time = await DnsProbe.BestTimeAsync(row.Choice.Provider!.Ipv4[0]);
                row.Speed.Text = time is { } t ? $"{Math.Max(1, Math.Round(t.TotalMilliseconds))} ms" : "No answer";
            }));
            compare.IsEnabled = true;
        };
        content.Children.Add(compare);
        foreach (var row in rows)
        {
            content.Children.Add(Layout(row.Button, row.Speed));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "DNS Servers",
            Content = new ScrollViewer { Content = content, MaxHeight = 380, Padding = new Thickness(0, 0, 14, 0) },
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        Choice? Chosen() => rows.Find(r => r.Button.IsChecked == true).Choice;
        void Update() => dialog.IsPrimaryButtonEnabled = Chosen() is { } c && !adapters.All(a => IsCurrent(c, a));
        foreach (var row in rows)
        {
            row.Button.Checked += (_, _) => Update();
        }
        Update();

        return await dialog.ShowAsync() == ContentDialogResult.Primary && Chosen() is { } chosen
            ? await ApplyAsync(xamlRoot, chosen, adapters)
            : null;
    }

    private static List<Choice> Choices(IReadOnlyList<DnsAdapter> adapters)
    {
        List<Choice> choices = [new("Automatic", "The servers of your network, the Windows default", null, _ => DnsSetting.Automatic)];
        choices.AddRange(DnsServers.Providers.Select(p => new Choice(p.Name, p.Description, p, _ => p.Setting)));

        var earlier = adapters.ToDictionary(a => a.Id, a => DnsServers.Earlier(a, OriginalValueStore.Default));
        var known = earlier.Values.OfType<DnsSetting>().Select(s => s.ToString()).Distinct().ToList();
        if (known.Count > 0)
        {
            choices.Add(new("Your earlier servers", string.Join("; ", known), null, a => earlier[a.Id] ?? DnsSetting.Automatic));
        }
        return choices;
    }

    private static bool IsCurrent(Choice choice, DnsAdapter adapter) => choice.Provider is { } provider
        ? DnsServers.ProviderOf(adapter) == provider
        : choice.For(adapter) == adapter.Setting;

    private static string Describe(DnsAdapter adapter) =>
        adapter.Setting.IsAutomatic ? "Automatic" : DnsServers.ProviderOf(adapter)?.Name ?? adapter.Setting.ToString();

    private static async Task<ScriptResult> ApplyAsync(XamlRoot xamlRoot, Choice choice, IReadOnlyList<DnsAdapter> adapters)
    {
        var progress = new RunProgressDialog(xamlRoot, "Changing DNS Servers...");
        var shown = progress.ShowAsync();
        var result = await ChangeAsync(choice, adapters, progress);
        progress.SetProgress(100);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;
        return result;
    }

    private static async Task<ScriptResult> ChangeAsync(Choice choice, IReadOnlyList<DnsAdapter> adapters, RunProgressDialog progress)
    {
        // Company and hotel networks often block other servers, and then no website would open any more.
        if (choice.Provider is { } provider)
        {
            progress.AddLog($"Asking {provider.Name}...", RunProgressDialog.LineStyle.Running);
            if (!await DnsProbe.AnswersAsync(provider.Ipv4))
            {
                var message = $"{provider.Name} does not answer on this network, so nothing was changed";
                progress.AddLog($"  {message}.", RunProgressDialog.LineStyle.Error);
                return new ScriptResult(false, message);
            }
            progress.AddLog($"  {provider.Name} answers", RunProgressDialog.LineStyle.Ok);
        }

        List<string> changed = [], failed = [];
        foreach (var adapter in adapters)
        {
            progress.AddLog($"Changing: {adapter.Name}...", RunProgressDialog.LineStyle.Running);
            try
            {
                await Task.Run(() => DnsServers.Set(adapter, choice.For(adapter)));
                changed.Add(adapter.Name);
                progress.AddLog($"  {adapter.Name} - done", RunProgressDialog.LineStyle.Ok);
            }
            catch (Exception ex)
            {
                failed.Add($"{adapter.Name} ({ex.Message})");
                progress.AddLog($"  {adapter.Name} - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
            }
        }
        await Task.Run(DnsServers.ForgetAnswers);

        var parts = new[] { (choice.Name + " is now used for", changed), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts));
    }

    private static RadioButton CreateButton(Choice choice)
    {
        var button = new RadioButton
        {
            GroupName = "DnsServers",
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = choice.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { Text = choice.Description, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
        AutomationProperties.SetName(button, choice.Name);
        return button;
    }

    private static Grid Layout(RadioButton button, TextBlock speed)
    {
        Grid.SetColumn(speed, 1);
        return new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto },
            },
            Children = { button, speed },
        };
    }
}
