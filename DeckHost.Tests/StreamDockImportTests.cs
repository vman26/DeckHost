using DeckHost.App.Profiles;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Models;
using DeckHost.Device.MiraBox;
using System.IO.Compression;
using System.Text;

namespace DeckHost.Tests;

/// <summary>Profiles of the StreamDock app (MiraBox, Ajazz), from an exported file or straight from the app's folder.</summary>
public sealed class StreamDockImportTests : IDisposable
{
    private const string Dev = "dev";
    private const string N4Pro = "VSDN4Pro";
    private const string N3 = "MBox-N3E";
    private const string Other = "293S";
    private const string ProfileName = "Studio";
    private const string Page = "PAGE-1.sdProfile";
    private const string Prefix = "com.hotspot.streamdock.";
    private const string Website = """{ "UUID": "com.hotspot.streamdock.system.website", "Settings": { "path": "https://example.com" }, "States": [ { "Title": "Site" } ] }""";
    private const string CtrlM = """{ "KeyCtrl": true, "QTKeyCode": 77, "VKeyCode": 77 }""";
    private const string ShiftF5 = """{ "RKeyShift": true, "QTKeyCode": 16777268, "VKeyCode": 116 }""";
    private const string NoKey = """{ "QTKeyCode": -1, "VKeyCode": -1 }""";

    private static readonly IReadOnlyList<ActionItemViewModel> Actions =
        [.. SystemPluginSet.Create().SelectMany(plugin => plugin.Actions.Select(action => ActionItemViewModel.Create(plugin.Id, plugin.Name, action)))];

    private static readonly IReadOnlyList<PhysicalControl> N4ProControls = ControlsOf(MiraBoxModels.N4Pro);

    private readonly string _root = Directory.CreateTempSubdirectory("deckhost-streamdock-tests").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static IReadOnlyList<PhysicalControl> ControlsOf(MiraBoxModel model) => model.Describe(Dev, model.ShortName, info: null, isConnected: false, detail: null).Controls;

    private string Zip(params (string Path, string Content)[] files)
    {
        var file = Path.Combine(_root, $"{Guid.NewGuid():N}.streamDockProfile");
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, content) in files)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open(), Encoding.UTF8);
            writer.Write(content);
        }

        return file;
    }

    private static string Root(string device, params string[] pages) =>
        $$"""{ "Name": "{{ProfileName}}", "DeviceModel": "20GBA9901", "DeviceUUID": "{{device}}", "Actions": {}, "Pages": { "Current": "{{pages[0]}}", "Pages": [ {{string.Join(", ", pages.Select(static page => $"\"{page}\""))}} ] } }""";

    private StreamDeckImportResult ImportActions(string actions, string device = N4Pro, IReadOnlyList<PhysicalControl>? controls = null) =>
        Import(Zip(("manifest.json", Root(device, Page)), ($"profiles/{Page}/manifest.json", $$"""{ "Name": "", "Actions": { {{actions}} } }""")), controls);

    private StreamDeckImportResult Import(string path, IReadOnlyList<PhysicalControl>? controls = null) =>
        StreamDeckProfileImporter.Import(path, Dev, controls ?? N4ProControls, Actions, Path.Combine(_root, "assets"));

    private static string Action(string name, string settings = "{}", string more = "") =>
        $$"""{ "UUID": "{{Prefix}}{{name}}", "Name": "{{name}}", "Settings": {{settings}}, "States": [ {} ]{{more}} }""";

    private ControlBinding ImportKey(string action) => Expect.Single(ImportActions($"\"0,2\": {action}").Layouts[0].Bindings);

    [TestCase(N4Pro, "0,2", "key.0", TestName = "Import_AnN4ProKeyInTheTopRow_CountsTheRowsFromBelow")]
    [TestCase(N4Pro, "4,1", "key.9", TestName = "Import_AnN4ProKeyInTheBottomRow_CountsTheRowsFromBelow")]
    [TestCase(N4Pro, "3,0", "encoder.3", TestName = "Import_AnN4ProKnob_IsInTheLowestRow")]
    [TestCase(N3, "2,1", "key.5", TestName = "Import_AnN3Key_CountsFromTheTop")]
    [TestCase(N3, "5,1", "button.1", TestName = "Import_AnN3Button_IsAfterTheKeys")]
    [TestCase(N3, "3,0", "encoder.0", TestName = "Import_TheBigN3Knob_IsTheFirst")]
    [TestCase(N3, "4,1", "encoder.2", TestName = "Import_TheRightSmallN3Knob_IsTheThird")]
    [TestCase(Other, "4,0", "key.4", TestName = "Import_AKeyOfAnotherModel_CountsFromTheTopLeft")]
    public void Import_AKey_LandsWhereItWas(string device, string place, string control)
    {
        // Arrange
        var controls = ControlsOf(device == N3 ? MiraBoxModels.N3 : device == Other ? MiraBoxModels.Sd293s : MiraBoxModels.N4Pro);

        // Act
        var result = ImportActions($"\"{place}\": {Website}", device, controls);

        // Assert
        Assert.That(Expect.Single(result.Layouts[0].Bindings).ControlId, Is.EqualTo(control));
    }

    [Test]
    public void Import_ASmallSideDisplay_StaysASideDisplay()
    {
        // Arrange
        var clock = Action("weather.action1", more: """, "Controller": "Information" """);

        // Act
        var result = ImportActions($"\"5,1\": {clock}", Other, ControlsOf(MiraBoxModels.Sd293s));

        // Assert
        Assert.That(Expect.Single(result.Layouts[0].Bindings).ControlId, Is.EqualTo("screen.1"));
    }

    [Test]
    public void Import_TheTouchStrip_FillsTheZonesInOrderAndIgnoresTheHiddenCopy()
    {
        // Act
        var result = ImportActions($"\"touchbar\": [ {Website}, {Website} ], \"-1,-1\": {Website}");

        // Assert
        Assert.That(result.Layouts[0].Bindings.Select(static binding => binding.ControlId), Is.EqualTo(new[] { "touch.0", "touch.1" }));
        Assert.That(result.NotPlaced, Is.Zero);
    }

    [Test]
    public void Import_AKeyTheDeviceLacks_IsLeftOutAndSaid()
    {
        // Act
        var result = ImportActions($"\"4,2\": {Website}", controls: ControlsOf(MiraBoxModels.N3));

        // Assert
        Assert.That(Expect.Single(result.Keys).State, Is.EqualTo(StreamDeckKeyState.NotPlaced));
    }

    [Test]
    public void Import_AnExportedProfile_HasItsPagesInOrder()
    {
        // Arrange
        const string second = "PAGE-2.sdProfile";
        var file = Zip(
            ("manifest.json", Root(N4Pro, Page, second)),
            ($"profiles/{Page}/manifest.json", $$"""{ "Actions": { "0,2": {{Action("page.next")}} } }"""),
            ($"profiles/{second}/manifest.json", $$"""{ "Actions": { "1,2": {{Action("page.goto", """{ "PageIndex": 1 }""")}} } }"""));

        // Act
        var result = Import(file);

        // Assert
        Assert.That(result.Layouts.Select(static layout => (layout.Name, layout.Kind)), Is.EqualTo(new[] { (ProfileName, (string?)null), ($"{ProfileName} page", ProfileKinds.Page) }));
        var back = Expect.Single(result.Layouts[1].Bindings).Action.Settings!;
        Assert.That((back.Get("mode"), back.Get("page")), Is.EqualTo(("specific", "1")));
    }

    [Test]
    public void Import_AFolder_OpensItsKeys()
    {
        // Arrange
        const string child = "CHILD";
        var file = Zip(
            ("manifest.json", Root(N4Pro, Page)),
            ($"profiles/{Page}/manifest.json", $$"""{ "Actions": { "0,2": {{Action("profile.openchild", $$"""{ "ProfileUUID": "{{child}}" }""")}} } }"""),
            ($"profiles/{child}.sdProfile/manifest.json", $$"""{ "Name": "Tools", "Actions": { "0,2": {{Action("profile.backtoparent")}}, "1,2": {{Action("profile.openchild", $$"""{ "ProfileUUID": "{{child}}" }""")}} } }"""));

        // Act
        var result = Import(file);

        // Assert
        var folder = result.Layouts[1];
        Assert.That((folder.Name, folder.Kind), Is.EqualTo(("Tools", ProfileKinds.Folder)));
        Assert.That(folder.Bindings[0].Action.ActionId, Is.EqualTo(FolderBackAction.ActionId));
        Assert.That(result.Layouts, Has.Count.EqualTo(3), "a folder that opens itself doesn't go on forever");
    }

    [TestCase("system.website", """{ "path": "https://example.com" }""", "system.open", "target", "https://example.com")]
    [TestCase("system.open", """{ "path": "C:/Apps/tool.exe" }""", "system.launch", "path", @"C:\Apps\tool.exe")]
    [TestCase("system.open", """{ "path": "/usr/bin/tool", "arguments": "--fast" }""", "system.launch", "arguments", "--fast")]
    [TestCase("system.close", """{ "path": "C:/Apps/tool.exe" }""", "system.launch", "does", "close")]
    [TestCase("system.text", """{ "pastedText": "hello", "isSendingEnter": true }""", "system.type-text", "text", "hello\n")]
    [TestCase("profile.rotate", """{ "ProfileUUID": "PreviousScene" }""", "builtin.switch-profile", "mode", "previous")]
    [TestCase("soundboard.playaudio", """{ "path": "/tmp/horn.mp3" }""", "system.sound", "file", "/tmp/horn.mp3")]
    [TestCase("hotkey.quickcontrol.displaydesktop", "{}", "system.hotkey", "preset", "show-desktop")]
    public void Import_AnActionOfTheApp_BecomesDeckHostsWithItsSettings(string name, string settings, string actionId, string key, string value)
    {
        // Act
        var binding = ImportKey(Action(name, settings));

        // Assert
        Assert.That((binding.Action.ActionId, binding.Action.Settings!.Get(key)), Is.EqualTo((actionId, value)));
    }

    [TestCase(0, "media.previous", StreamDeckKeyState.Ready)]
    [TestCase(1, "media.playpause", StreamDeckKeyState.Ready)]
    [TestCase(2, "media.next", StreamDeckKeyState.Ready)]
    [TestCase(3, "media.stop", StreamDeckKeyState.Ready)]
    [TestCase(4, "media.mute", StreamDeckKeyState.NeedsAttention)]
    public void Import_AMediaKey_IsTheSameOneAndAsksForACheckWhereVersionsDiffer(int index, string actionId, StreamDeckKeyState state)
    {
        // Act
        var result = ImportActions($"\"0,2\": {Action("system.multimedia", $$"""{ "actionIdx": {{index}} }""")}");

        // Assert
        Assert.That((result.Layouts[0].Bindings[0].Action.ActionId, result.Keys[0].State), Is.EqualTo((actionId, state)));
    }

    [Test]
    public void Import_APasswordKey_NeverCopiesThePassword()
    {
        // Arrange
        const string password = "hunter2";

        // Act
        var result = ImportActions($"\"0,2\": {Action("system.password", $$"""{ "pastedText": "{{password}}" }""")}");

        // Assert
        Assert.That(result.Layouts[0].Bindings[0].Action.Settings!.Select(static setting => setting.Value), Has.None.Contains(password));
        Assert.That(result.Keys[0].State, Is.EqualTo(StreamDeckKeyState.NeedsAttention));
    }

    [Test]
    public void Import_AHotkeyOnAKey_UsesItsFirstCombination()
    {
        // Act
        var binding = ImportKey(Action("system.hotkey", $$"""{ "Hotkeys": [ {{CtrlM}}, {{ShiftF5}} ] }"""));

        // Assert
        Assert.That((binding.ActionKind, binding.Action.Settings!.Get("keys")), Is.EqualTo((ProfileActionKind.Single, "Ctrl+M")));
    }

    [Test]
    public void Import_AHotkeyOnAKnob_HasOneForEachDirectionAndThePress()
    {
        // Act
        var result = ImportActions($"\"0,0\": {Action("system.hotkey", $$"""{ "Hotkeys": [ {{CtrlM}}, {{NoKey}}, {{ShiftF5}} ] }""")}");

        // Assert
        var workflow = Expect.Single(result.Layouts[0].Bindings).Workflow!;
        var rows = workflow.Links.Select(link => (workflow.Find(link.From)!.Settings!.Get(WorkflowKeys.On), workflow.Find(link.To)!.Action!.Settings!.Get("keys")));
        Assert.That(rows, Is.EqualTo(new[] { (WorkflowTriggers.RotateLeft, "Ctrl+M"), (WorkflowTriggers.Down, "Shift+F5") }));
        Assert.That(result.Keys[0].State, Is.EqualTo(StreamDeckKeyState.Ready));
    }

    [Test]
    public void Import_AMediaKnob_TurnsThroughTheTracks()
    {
        // Act
        var result = ImportActions($"\"0,0\": {Action("system.multimedia", """{ "actionIdx": 1 }""")}");

        // Assert
        var workflow = Expect.Single(result.Layouts[0].Bindings).Workflow!;
        Assert.That(workflow.Nodes.Select(static node => node.Action?.ActionId).OfType<string>(), Is.EqualTo(new[] { "media.previous", "media.next", "media.playpause" }));
    }

    [Test]
    public void Import_AMultiAction_KeepsTheWaitAfterAStep()
    {
        // Arrange
        const int wait = 750;
        var first = Action("system.website", """{ "path": "https://example.com" }""", $$""", "MultiActionDelays": { "Delay2": {{wait}} }""");

        // Act
        var binding = ImportKey(Action("multiactions.routine", more: $", \"Actions\": [ {first}, {Action("page.next")} ]"));

        // Assert
        Assert.That(binding.ActionKind, Is.EqualTo(ProfileActionKind.MultiAction));
        Assert.That(binding.Steps.Select(static step => (step.Action.ActionId, step.DelayMs)), Is.EqualTo(new[] { ("system.open", 0), ("builtin.page", wait) }));
    }

    [Test]
    public void Import_AToggleOfTwo_BecomesAMultiActionSwitch()
    {
        // Act
        var binding = ImportKey(Action("multiactions.toggle", more: $", \"Actions\": [ {Action("page.next")}, {Action("page.previous")} ]"));

        // Assert
        Assert.That(binding.ActionKind, Is.EqualTo(ProfileActionKind.MultiActionSwitch));
        Assert.That(binding.Steps.Select(static step => step.Group), Is.EqualTo(new[] { StepGroups.First, StepGroups.Second }));
    }

    [TestCase("device.brightness", StreamDeckKeyState.NeedsAttention, 0)]
    [TestCase("obsstudio.record", StreamDeckKeyState.MissingPlugin, 1)]
    public void Import_AnActionDeckHostLacks_KnowsTheAppsOwnFromAPlugins(string name, StreamDeckKeyState state, int missingPlugins)
    {
        // Act
        var result = ImportActions($"\"0,2\": {Action(name)}");

        // Assert
        Assert.That(result.Keys[0].State, Is.EqualTo(state));
        Assert.That(StreamDeckProfileImporter.FindMissingPlugins(result.UnavailableActions, []), Has.Count.EqualTo(missingPlugins));
    }

    [TestCase("page.png", true, TestName = "Import_APictureOfThePage_ComesAlong")]
    [TestCase("shared.png", true, TestName = "Import_APictureOfTheProfile_ComesAlong")]
    [TestCase("Images/btn_back", false, TestName = "Import_AnIconOfTheApp_IsNoPicture")]
    public void Import_AKeysPicture_IsFound(string image, bool found)
    {
        // Arrange
        var key = $$"""{ "UUID": "{{Prefix}}page.next", "States": [ { "Image": "{{image}}", "Title": "Hidden", "ShowTitle": false } ] }""";
        var file = Zip(
            ("manifest.json", Root(N4Pro, Page)),
            ("Images/shared.png", "shared"),
            ($"profiles/{Page}/manifest.json", $$"""{ "Actions": { "0,2": {{key}} } }"""),
            ($"profiles/{Page}/Images/page.png", "page"));

        // Act
        var appearance = Import(file).Layouts[0].Bindings[0].Appearance;

        // Assert
        Assert.That((appearance.ImagePath is not null, appearance.Text), Is.EqualTo((found, (string?)null)));
    }

    // The app's own folder: the first page is in the profile's own manifest and named after its folder.
    private string InstalledProfile()
    {
        const string own = "OWN.sdProfile";
        const string second = "PAGE-2.sdProfile";
        var folder = Path.Combine(_root, "profiles", own);
        Write(Path.Combine(folder, "manifest.json"), $$"""{ "Name": "{{ProfileName}}", "DeviceUUID": "{{N4Pro}}", "Actions": { "0,2": {{Website}} }, "Pages": { "Pages": [ "{{own}}", "{{second}}" ] } }""");
        Write(Path.Combine(folder, "manifest.json.A.bak"), "{}");
        Write(Path.Combine(folder, "profiles", second, "manifest.json"), $$"""{ "Actions": { "1,2": {{Website}} } }""");
        Write(Path.Combine(_root, "profiles", "BROKEN.sdProfile", "manifest.json"), "{ not json");
        return folder;

        static void Write(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, Encoding.UTF8);
        }
    }

    [Test]
    public void Import_AProfileInTheAppsFolder_ReadsItWithoutAnExport()
    {
        // Act
        var result = Import(InstalledProfile());

        // Assert
        Assert.That(result.Layouts.Select(static layout => Expect.Single(layout.Bindings).ControlId), Is.EqualTo(new[] { "key.0", "key.1" }));
    }

    [Test]
    public void FindInstalled_TheAppsFolder_ListsItsProfilesWithoutTheUnreadableOnes()
    {
        // Arrange
        var folder = InstalledProfile();

        // Act
        var found = StreamDockProfile.FindInstalled([Path.GetDirectoryName(folder)!, Path.Combine(_root, "not-there")]);

        // Assert
        Assert.That(found, Is.EqualTo(new[] { new StreamDockInstalledProfile(ProfileName, folder, N4Pro, Pages: 2) }));
    }
}
