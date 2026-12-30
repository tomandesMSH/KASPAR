using System.Xml.Linq;
using KASPAR.Services.Tweaks;
using Microsoft.Win32;
using Xunit;

namespace KASPAR.Tests;

public sealed class ContextMenuItemsTests
{
    private const RegistryHive User = RegistryHive.CurrentUser;
    private const RegistryHive Machine = RegistryHive.LocalMachine;
    private const string Zip = "{23170F69-40C1-278A-1000-000100020000}";
    private const string Other = "{11111111-2222-3333-4444-555555555555}";
    private const string Classes = @"Software\Classes\";
    private const string ZipFile = @"C:\Program Files\7-Zip\7-zip.dll";

    private readonly FakeRegistry _registry = new();

    private IReadOnlyList<ContextMenuItem> List(params ContextMenuPackage[] packages) => ContextMenuItems.List(
        _registry, packages,
        text => text.Replace("%ProgramFiles%", @"C:\Program Files").Replace("%SystemRoot%", @"C:\Windows"),
        text => text == @"@C:\Program Files\App\app.dll,-1" ? "Loaded &text" : null,
        @"C:\Windows");

    private void AddHandler(RegistryHive hive, string place, string key, string value, string id, string file)
    {
        _registry.WriteValue(hive, $@"{Classes}{place}\shellex\ContextMenuHandlers\{key}", "", value);
        _registry.WriteValue(hive, $@"{Classes}CLSID\{id}\InprocServer32", "", file);
    }

    private string AddVerb(RegistryHive hive, string place, string key, string command, string? text = null)
    {
        var path = $@"{Classes}{place}\shell\{key}";
        _registry.WriteValue(hive, $@"{path}\command", "", command);
        if (text is not null)
        {
            _registry.WriteValue(hive, path, "", text);
        }
        return path;
    }

    [Fact]
    public void A_handler_in_several_places_is_one_item_that_can_be_hidden_and_shown()
    {
        AddHandler(Machine, "*", "7-Zip", Zip.ToLowerInvariant(), Zip, @"%ProgramFiles%\7-Zip\7-zip.dll");
        AddHandler(Machine, "Directory", "7-Zip", Zip, Zip, ZipFile);

        var item = Assert.Single(List());
        Assert.Equal(("7-Zip", ZipFile, true), (item.Name, item.Program, item.Shown));

        ContextMenuItems.SetShown(_registry, item, shown: false);
        Assert.Equal("", _registry.ReadValue(User, ContextMenuItems.Blocked, Zip));
        Assert.False(Assert.Single(List()).Shown);

        ContextMenuItems.SetShown(_registry, List()[0], shown: true);
        Assert.Empty(_registry.ValueNames(User, ContextMenuItems.Blocked));
        Assert.True(Assert.Single(List()).Shown);
    }

    [Fact]
    public void An_item_another_tool_blocked_for_all_users_can_be_shown()
    {
        AddHandler(Machine, "*", "7-Zip", Zip, Zip, ZipFile);
        _registry.WriteValue(Machine, ContextMenuItems.Blocked, Zip.ToLowerInvariant(), "7-Zip");
        _registry.WriteValue(Machine, ContextMenuItems.Blocked, Other, "");
        Assert.False(List()[0].Shown);

        ContextMenuItems.SetShown(_registry, List()[0], shown: true);

        Assert.True(List()[0].Shown);
        Assert.Equal([Other], _registry.ValueNames(Machine, ContextMenuItems.Blocked));
    }

    [Fact]
    public void Handlers_of_Windows_and_missing_ones_are_left_out()
    {
        AddHandler(Machine, "*", "Sharing", Zip, Zip, @"%SystemRoot%\system32\ntshrui.dll");
        AddHandler(Machine, "*", "New", Other, Other, "shell32.dll");
        _registry.WriteValue(Machine, $@"{Classes}*\shellex\ContextMenuHandlers\Gone", "", "{99999999-2222-3333-4444-555555555555}");
        _registry.WriteValue(Machine, $@"{Classes}*\shellex\ContextMenuHandlers\Switched off", "", "-" + Zip);

        Assert.Empty(List());
    }

    [Fact]
    public void A_handler_named_by_its_class_gets_a_readable_name()
    {
        AddHandler(User, "Folder", Zip, "", Zip, ZipFile);
        Assert.Equal("7-zip.dll", Assert.Single(List()).Name);

        _registry.WriteValue(User, $@"{Classes}CLSID\{Zip}", "", "7-Zip Shell Extension");
        Assert.Equal("7-Zip Shell Extension", Assert.Single(List()).Name);
    }

    [Fact]
    public void A_dotnet_handler_is_not_taken_for_a_part_of_Windows()
    {
        AddHandler(Machine, "*", "Net", Zip, Zip, @"C:\Windows\System32\mscoree.dll");
        _registry.WriteValue(Machine, $@"{Classes}CLSID\{Zip}\InprocServer32", "CodeBase", "file:///C:/Program%20Files/Net/menu.dll");

        Assert.Equal(@"C:\Program Files\Net\menu.dll", Assert.Single(List()).Program);
    }

    [Fact]
    public void A_command_in_several_places_is_one_item_that_can_be_hidden_and_shown()
    {
        const string command = @"""C:\Code\Code.exe"" ""%1""";
        var paths = new[]
        {
            AddVerb(Machine, "*", "VSCode", command, "Open w&ith Code"),
            AddVerb(Machine, "Directory", "VSCode", command, "Open w&ith Code"),
        };

        var item = Assert.Single(List());
        Assert.Equal(("Open with Code", command, true), (item.Name, item.Program, item.Shown));

        ContextMenuItems.SetShown(_registry, item, shown: false);
        Assert.All(paths, p => Assert.Equal("", _registry.ReadValue(Machine, p, "LegacyDisable")));
        Assert.False(Assert.Single(List()).Shown);

        ContextMenuItems.SetShown(_registry, List()[0], shown: true);
        Assert.All(paths, p => Assert.Null(_registry.ReadValue(Machine, p, "LegacyDisable")));
    }

    [Fact]
    public void Commands_of_Windows_and_those_of_a_double_click_are_left_out()
    {
        AddVerb(Machine, "Directory", "cmd", @"%SystemRoot%\System32\cmd.exe /k");
        AddVerb(Machine, "Drive", "find", "explorer.exe");
        AddVerb(Machine, "Folder", "open", @"C:\App\app.exe");
        AddVerb(Machine, "Directory", "browse", @"C:\App\app.exe");
        _registry.WriteValue(Machine, $@"{Classes}Directory\shell", "", "Browse");
        _registry.WriteValue(Machine, AddVerb(Machine, "*", "helper", @"C:\App\app.exe"), "ProgrammaticAccessOnly", "");

        Assert.Empty(List());
    }

    [Fact]
    public void A_command_the_user_added_is_listed_even_if_it_runs_a_program_of_Windows()
    {
        AddVerb(User, @"Directory\Background", "mine", "cmd.exe /k", "My prompt");
        Assert.Equal("My prompt", Assert.Single(List()).Name);
    }

    [Theory]
    [InlineData(@"@%ProgramFiles%\App\app.dll,-1", "Loaded text")]
    [InlineData("@gone.dll,-1", "app")]
    [InlineData("Copy && &paste", "Copy & paste")]
    public void Reads_the_text_of_a_command(string text, string expected)
    {
        _registry.WriteValue(Machine, AddVerb(Machine, "*", "app", @"C:\App\app.exe"), "MUIVerb", text);
        Assert.Equal(expected, Assert.Single(List()).Name);
    }

    [Fact]
    public void All_classes_of_an_app_are_one_item()
    {
        // The same class can also be registered the old way. That must not give a second switch.
        AddHandler(Machine, "*", "7-Zip", Zip, Zip, ZipFile);
        var app = new ContextMenuPackage("App", "Maker", [Zip, Other]);
        Assert.Equal(("App", "Maker", true), (List(app).Single().Name, List(app).Single().Detail, List(app).Single().Shown));

        ContextMenuItems.SetShown(_registry, List(app)[0], shown: false);
        Assert.Equal([Zip, Other], _registry.ValueNames(User, ContextMenuItems.Blocked));
        Assert.False(Assert.Single(List(app)).Shown);
    }

    [Fact]
    public void Finds_only_the_classes_for_the_menu_in_a_manifest()
    {
        var manifest = XDocument.Parse($"""
            <Package xmlns="urn:a" xmlns:com="urn:com" xmlns:desktop4="urn:4" xmlns:desktop5="urn:5" xmlns:desktop9="urn:9">
              <com:Class Id="99999999-2222-3333-4444-555555555555" />
              <desktop4:FileExplorerContextMenus>
                <desktop4:ItemType Type="*"><desktop4:Verb Id="A" Clsid="{Zip.Trim('{', '}').ToLowerInvariant()}" /></desktop4:ItemType>
                <desktop5:ItemType Type="Directory"><desktop5:Verb Id="A" Clsid="{Zip.Trim('{', '}')}" /></desktop5:ItemType>
              </desktop4:FileExplorerContextMenus>
              <desktop9:FileExplorerClassicContextMenuHandler>
                <desktop9:ExtensionHandler Type="*" Clsid="{Other.Trim('{', '}')}" />
              </desktop9:FileExplorerClassicContextMenuHandler>
              <desktop4:ThumbnailHandler Clsid="88888888-2222-3333-4444-555555555555" />
            </Package>
            """);

        Assert.Equal([Zip, Other], ContextMenuItems.ClassesIn(manifest));
    }

    [SystemFact]
    public async Task Entries_can_be_hidden_and_shown_in_the_real_registry()
    {
        var registry = new SystemRegistry();
        var name = "KASPAR test " + Guid.NewGuid().ToString("N");
        var id = Guid.NewGuid().ToString("B").ToUpperInvariant();
        var verb = $@"{Classes}*\shell\{name}";
        var handler = $@"{Classes}*\shellex\ContextMenuHandlers\{name}";
        var server = $@"{Classes}CLSID\{id}";
        registry.WriteValue(User, $@"{verb}\command", "", @"""%windir%\System32\notepad.exe"" ""%1""");
        registry.WriteValue(User, handler, "", id);
        registry.WriteValue(User, $@"{server}\InprocServer32", "", @"C:\KASPAR test\menu.dll");
        try
        {
            async Task<List<ContextMenuItem>> Find()
            {
                var all = await ContextMenuItems.ListAsync();
                Assert.All(all, i => Assert.False(string.IsNullOrWhiteSpace(i.Name)));
                return all.Where(i => i.Name == name).ToList();
            }

            var items = await Find();
            Assert.Equal(2, items.Count);
            Assert.Contains(items, i => i.Detail.Contains("Microsoft"));
            foreach (var shown in new[] { false, true })
            {
                items.ForEach(i => ContextMenuItems.SetShown(i, shown));
                items = await Find();
                Assert.Equal([shown, shown], items.Select(i => i.Shown));
            }
            Assert.Null(registry.ReadValue(User, ContextMenuItems.Blocked, id));
        }
        finally
        {
            registry.DeleteValue(User, ContextMenuItems.Blocked, id);
            foreach (var key in new[] { $@"{verb}\command", verb, handler, $@"{server}\InprocServer32", server })
            {
                registry.DeleteKey(User, key);
            }
        }
    }
}
