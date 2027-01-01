using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using KASPAR.Models;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

/// <summary>The website has its own copy of the catalog and promises to show exactly what a tweak writes.</summary>
public partial class WebsiteTests
{
    private const string Text = @"""(?:[^""\\]|\\.)*""";

    private static readonly string Page = File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ThisFile())!, "..", "..", "web", "index.html"));
    private static readonly string Catalog = Page[Page.IndexOf("const CATALOG = [", StringComparison.Ordinal)..Page.IndexOf("const esc =", StringComparison.Ordinal)];

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static IEnumerable<ScriptDefinition> Scripts => ScriptCatalog.Categories.SelectMany(c => c.Scripts);

    /// <summary>The part of the page about one tweak.</summary>
    private static Dictionary<string, string> Entries() =>
        Catalog.Split("{ id: ").Skip(1).ToDictionary(e => Unquote(Regex.Match(e, $"^{Text}").Value));

    private static string Unquote(string text) => JsonSerializer.Deserialize<string>(text)!;

    private static string? Field(string entry, string name) =>
        Regex.Match(entry, $@"[ ,]{name}: ({Text})") is { Success: true } match ? Unquote(match.Groups[1].Value) : null;

    [Fact]
    public void Lists_the_same_tweaks_in_the_same_order()
    {
        Assert.Equal(Scripts.Select(s => s.Id), Entries().Keys);
        Assert.Contains($"<h2>{Scripts.Count()} tweaks,", Page);
    }

    [Fact]
    public void Lists_every_tweak_in_its_category()
    {
        var categories = Catalog.Split("{ app: ").Skip(1)
            .Select(c => (Unquote(Regex.Match(c, $"^{Text}").Value), Regex.Matches(c, @"\{ id: ").Count));
        Assert.Equal(ScriptCatalog.Categories.Select(c => (c.Name, c.Scripts.Count)), categories);
    }

    [Fact]
    public void Describes_the_tweaks_like_the_app()
    {
        var entries = Entries();
        Assert.Equal(
            Scripts.Select(s => (s.Id, (string?)s.Name, (string?)s.Description, (string?)s.Tag.ToString(), s.Interactive, s.DocsAnchor,
                s.MinBuild == 0 ? null : s.RequiredWindows)),
            entries.Select(e => (e.Key, Field(e.Value, "app"), Field(e.Value, "appDesc"), Field(e.Value, "tag"),
                e.Value.Contains(" interactive: true"), Field(e.Value, "docs"), Field(e.Value, "needs"))));
    }

    [Fact]
    public void Shows_the_registry_values_the_app_writes()
    {
        var entries = Entries();
        foreach (var script in Scripts.Where(s => s.RegistryValues is not null))
        {
            var expected = script.RegistryValues!.Values.Select(v => string.Join(" | ", script.Id,
                v.Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU", v.Path, v.Name.Length == 0 ? "(Default)" : v.Name,
                v.Value is int ? "DW" : "SZ", Shown(v.Value), Shown(v.RevertValue)));
            var actual = Write().Matches(entries[script.Id]).Select(m => string.Join(" | ", script.Id,
                m.Groups[1].Value, Path(m.Groups[2].Value), Unquote(m.Groups[3].Value),
                m.Groups[4].Value, Unquote(m.Groups[5].Value), Unquote(m.Groups[6].Value).Replace("key deleted", "deleted")));
            Assert.Equal(expected, actual);
        }

        static string Shown(object? value) => value switch { null => "deleted", string text => $"\"{text}\"", _ => value.ToString()! };
        static string Path(string text) => Unquote(text == "CDM" ? Regex.Match(Page, $"const CDM = ({Text})").Groups[1].Value : text);
    }

    [GeneratedRegex($@"\br\((HKCU|HKLM), (CDM|{Text}), ({Text}), (DW|SZ), ({Text}), ({Text})\)")]
    private static partial Regex Write();
}
