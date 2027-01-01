using System.Net;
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
    private const string OwnName = "Your own servers";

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

        var ownBox = new TextBox { PlaceholderText = "192.168.1.5, fd00::5" };
        AutomationProperties.SetName(ownBox, "Addresses of your own servers");
        var ownHint = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        var ownButton = CreateButton(new(OwnName, "For example a Pi-hole or the servers of your company", null, _ => DnsSetting.Automatic));
        if (!rows.Any(r => r.Button.IsChecked == true) && adapters.Select(a => a.Setting).Distinct().Count() == 1)
        {
            ownBox.Text = adapters[0].Setting.ToString();
            ownButton.IsChecked = true;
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
        content.Children.Add(ownButton);
        var own = new StackPanel { Spacing = 4, Margin = new Thickness(28, 0, 0, 0), Children = { ownBox, ownHint } };
        content.Children.Add(own);

        // Null until Windows has said it. Then the box stays disabled, and nothing about the encryption is changed.
        IReadOnlySet<IPAddress>? encrypted = null;
        var encrypt = new CheckBox { Content = "Encrypt the lookups (DNS over HTTPS)", IsEnabled = false };
        var encryptHint = new TextBlock { FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
        if (DnsEncryption.IsSupported)
        {
            content.Children.Add(encrypt);
            content.Children.Add(encryptHint);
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
        Choice? Chosen() => ownButton.IsChecked != true
            ? rows.Find(r => r.Button.IsChecked == true).Choice
            : DnsServers.Parse(ownBox.Text, out _) is { } setting ? new Choice(OwnName, "", null, _ => setting) : null;
        void Update()
        {
            own.Visibility = ownButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ownHint.Text = DnsServers.Parse(ownBox.Text, out var problem) switch
            {
                null => problem,
                { Ipv6: "" } when adapters.Any(a => a.HasIpv6) =>
                    "Without an IPv6 address, Windows may also ask the IPv6 servers of your network.",
                _ => "",
            };
            var chosen = Chosen();
            encrypt.IsEnabled = encrypted is not null && chosen?.Provider is not null;
            dialog.IsPrimaryButtonEnabled = chosen is not null
                && (!adapters.All(a => IsCurrent(chosen, a)) || WantedEncryption(chosen) is not null);
        }
        // Null if it stays as it is.
        bool? WantedEncryption(Choice choice) =>
            encrypted is not null && choice.Provider is { } p && encrypt.IsChecked == true != DnsEncryption.IsOn(p, encrypted)
                ? encrypt.IsChecked == true
                : null;
        async Task LoadEncryptionAsync()
        {
            try
            {
                if (await Task.Run(() => DnsEncryption.IsProhibited(new SystemRegistryReader())))
                {
                    encryptHint.Text = "A policy on this PC does not allow it.";
                    return;
                }
                encryptHint.Text = "Checking...";
                var servers = await Task.Run(DnsEncryption.EncryptedServers);
                encrypt.IsChecked = adapters.Select(DnsServers.ProviderOf).OfType<DnsProvider>().ToList() is { Count: > 0 } used
                    && used.All(p => DnsEncryption.IsOn(p, servers));
                encrypted = servers;
                encryptHint.Text = "Only for the providers above. Others on the network cannot read which sites you look up. "
                    + "Where a network blocks this, Windows asks without encryption.";
                Update();
            }
            catch (Exception ex)
            {
                encryptHint.Text = ex.Message;
            }
        }
        foreach (var button in rows.Select(r => r.Button).Append(ownButton))
        {
            button.Checked += (_, _) => Update();
        }
        ownBox.TextChanged += (_, _) => Update();
        encrypt.Checked += (_, _) => Update();
        encrypt.Unchecked += (_, _) => Update();
        Update();
        if (DnsEncryption.IsSupported)
        {
            _ = LoadEncryptionAsync();
        }

        return await dialog.ShowAsync() == ContentDialogResult.Primary && Chosen() is { } chosen
            ? await ApplyAsync(xamlRoot, chosen, adapters, encrypted is null ? null : encrypt.IsChecked == true, WantedEncryption(chosen))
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

    private static async Task<ScriptResult> ApplyAsync(
        XamlRoot xamlRoot, Choice choice, IReadOnlyList<DnsAdapter> adapters, bool? isEncrypted, bool? change)
    {
        var progress = new RunProgressDialog(xamlRoot, "Changing DNS Servers...");
        var shown = progress.ShowAsync();
        var result = await ChangeAsync(choice, adapters, isEncrypted == true, change, progress);
        progress.SetProgress(100);
        progress.Finish();
        // The next dialog can only open once this one is closed.
        await shown;
        return result;
    }

    /// <param name="encrypt">Whether the lookups are encrypted afterwards.</param>
    /// <param name="change">What to tell Windows about the encryption, or null if it stays as it is.</param>
    private static async Task<ScriptResult> ChangeAsync(
        Choice choice, IReadOnlyList<DnsAdapter> adapters, bool encrypt, bool? change, RunProgressDialog progress)
    {
        // Company and hotel networks often block other servers, and then no website would open any more.
        if (choice.Provider is { } provider)
        {
            progress.AddLog($"Asking {provider.Name}...", RunProgressDialog.LineStyle.Running);
            if (!await (encrypt ? DnsProbe.AnswersEncryptedAsync(provider.EncryptedUrl, provider.Ipv4) : DnsProbe.AnswersAsync(provider.Ipv4)))
            {
                var message = $"{provider.Name} does not answer{(encrypt ? " encrypted" : "")} on this network, so nothing was changed";
                progress.AddLog($"  {message}.", RunProgressDialog.LineStyle.Error);
                return new ScriptResult(false, message);
            }
            progress.AddLog($"  {provider.Name} answers", RunProgressDialog.LineStyle.Ok);

            // Before the servers, so that they are never asked in readable form first.
            if (change is { } on)
            {
                progress.AddLog($"Turning encryption {(on ? "on" : "off")}...", RunProgressDialog.LineStyle.Running);
                try
                {
                    await Task.Run(() => DnsEncryption.Set(provider, on));
                    progress.AddLog("  Encryption - done", RunProgressDialog.LineStyle.Ok);
                }
                catch (Exception ex)
                {
                    progress.AddLog($"  Encryption - failed: {ex.Message}", RunProgressDialog.LineStyle.Error);
                    return new ScriptResult(false, $"{ex.Message} The servers were not changed.");
                }
            }
        }
        else if (choice.Name == OwnName)
        {
            // A typing mistake would do the same. One that is only switched off right now should not stop the others.
            var servers = choice.For(adapters[0]).Ipv4.Split(',');
            progress.AddLog("Asking your servers...", RunProgressDialog.LineStyle.Running);
            var answers = await Task.WhenAll(servers.Select(s => DnsProbe.AnswersAsync([s])));
            foreach (var (server, isAnswer) in servers.Zip(answers))
            {
                progress.AddLog($"  {server} {(isAnswer ? "answers" : "does not answer")}",
                    isAnswer ? RunProgressDialog.LineStyle.Ok : RunProgressDialog.LineStyle.Error);
            }
            if (!answers.Contains(true))
            {
                return new ScriptResult(false, "Your servers do not answer, so nothing was changed");
            }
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

        var parts = new[] { ($"{choice.Name} {(choice.Name == OwnName ? "are" : "is")} now used for", changed), ("could not change", failed) }
            .Where(p => p.Item2.Count > 0)
            .Select(p => $"{p.Item1} {string.Join(", ", p.Item2)}");
        var encryption = changed.Count == 0 || choice.Provider is null ? ""
            : encrypt ? "; lookups are encrypted"
            : change is false ? "; lookups are no longer encrypted" : "";
        return new ScriptResult(failed.Count == 0, string.Join("; ", parts) + encryption);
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
