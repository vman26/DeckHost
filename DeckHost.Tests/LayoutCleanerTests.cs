using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Sharing;

namespace DeckHost.Tests;

public sealed class LayoutCleanerTests
{
    private const string Plugin = "test.plugin";
    private const string Key = "key.0";
    private const string RootId = "profile.20260102.abc";
    private const string FolderId = "profile.20260102.abc.folder.1";
    private const string OwnFile = @"D:\Mine\show.exe";
    private const string IconFile = "/icons/mdi/play.svg";
    private const string PlainSvg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path fill="currentColor" d="M0 0h1"/></svg>""";

    private static readonly IReadOnlyList<ActionSettingDefinition> Settings =
    [
        new("title", "Title"),
        new("password", "Password", ActionSettingKind.Secret),
        new("file", "File", ActionSettingKind.FilePath),
        new("keys", "Keys", ActionSettingKind.Hotkey),
        new("typed", "Typed"),
    ];

    private static ActionReference Action(params (string Key, string Value)[] settings) =>
        new(Plugin, "Test", "test.run", "Run", InputCapabilities.Press, OutputCapabilities.None, new ActionSettings(settings.Select(static pair => new KeyValuePair<string, string>(pair.Key, pair.Value))));

    private static ControlBinding Binding(ActionReference action, ControlAppearance? look = null) =>
        new(Key, ProfileActionKind.Single, action, look ?? new ControlAppearance(), []);

    private static DeviceProfile Profile(params ControlBinding[] bindings) => new(RootId, "Mine", "device.serial123", bindings);

    private static CleanedLayout Clean(DeviceProfile profile, bool isLoaded = true, string svg = PlainSvg, params DeviceProfile[] more) =>
        new LayoutCleaner(
            new PrivateText(["Jolanda"]),
            _ => isLoaded ? Settings : null,
            path => path == IconFile ? ("mdi/play", svg) : null,
            static (_, key) => key == "typed")
        .Clean([profile, .. more], []);

    private static ActionSettings SettingsIn(CleanedLayout cleaned) => cleaned.Layouts[0].Bindings[0].Action.EffectiveSettings;

    [Test]
    [TestCase("password", "hunter2")]
    [TestCase("file", OwnFile)]
    [TestCase("title", "Call Jolanda")]
    [TestCase("typed", "anything at all")]
    [TestCase("title@press", "/home/me/x")]
    public void Clean_PrivateSetting_IsLeftOutAndSaid(string key, string value)
    {
        // Act
        var cleaned = Clean(Profile(Binding(Action((key, value)))));

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SettingsIn(cleaned), Is.Empty);
            Assert.That(cleaned.LeftOut.Single().ControlId, Is.EqualTo(Key));
        }
    }

    [Test]
    [TestCase("title", "Next")]
    [TestCase("keys", "Ctrl+Shift+M")]
    [TestCase("file", "notepad.exe")]
    [TestCase("title@press", "Next")]
    public void Clean_HarmlessSetting_Stays(string key, string value)
    {
        // Act
        var cleaned = Clean(Profile(Binding(Action((key, value)))));

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SettingsIn(cleaned).Get(key), Is.EqualTo(value));
            Assert.That(cleaned.LeftOut, Is.Empty);
        }
    }

    [Test]
    public void Clean_SettingNobodyDeclares_IsLeftOut()
    {
        // Act
        var cleaned = Clean(Profile(Binding(Action(("unknown", "x")))));

        // Assert
        Assert.That(SettingsIn(cleaned), Is.Empty);
    }

    [Test]
    public void Clean_PluginNotLoaded_LeavesAllItsSettingsOut()
    {
        // Act
        var cleaned = Clean(Profile(Binding(Action(("title", "Next")))), isLoaded: false);

        // Assert
        Assert.That(SettingsIn(cleaned), Is.Empty);
    }

    [Test]
    public void Clean_IdsAndDevice_AreNotTheUsersOwn()
    {
        // Arrange
        var folder = new DeviceProfile(FolderId, "Tools", "device.serial123", []) { ParentId = RootId, Kind = ProfileKinds.Folder };

        // Act
        var cleaned = Clean(Profile(Binding(Action(("folder", FolderId)))), more: folder);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cleaned.Layouts.Select(static layout => layout.DeviceId), Is.All.Empty);
            Assert.That(cleaned.Layouts.Select(static layout => layout.Id), Has.None.Contains("2026"));
            Assert.That(cleaned.Layouts[1].ParentId, Is.EqualTo(cleaned.Layouts[0].Id));
            Assert.That(SettingsIn(cleaned).Get("folder"), Is.EqualTo(cleaned.Layouts[1].Id));
        }
    }

    [Test]
    public void Clean_Pictures_AreLeftOut()
    {
        // Arrange
        var profile = Profile(Binding(Action(), new ControlAppearance("Go", OwnFile))) with
        {
            Background = new ProfileBackground("#112233", OwnFile) { Layers = [new BackgroundLayer(BackgroundLayerKinds.Image) { ImagePath = OwnFile }] },
        };

        // Act
        var cleaned = Clean(profile);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cleaned.Layouts[0].Bindings[0].Appearance, Is.EqualTo(new ControlAppearance("Go")));
            Assert.That(cleaned.Layouts[0].Background, Is.EqualTo(new ProfileBackground("#112233")));
            Assert.That(cleaned.LeftOut, Has.Count.EqualTo(2));
        }
    }

    [Test]
    [TestCase(PlainSvg, "icons/mdi/play.svg")]
    [TestCase("""<svg xmlns="http://www.w3.org/2000/svg"><script/></svg>""", null)]
    public void Clean_Icon_GoesAlongWhenItOnlyDraws(string svg, string? expected)
    {
        // Act
        var cleaned = Clean(Profile(Binding(Action(), new ControlAppearance { IconPath = IconFile })), svg: svg);

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cleaned.Layouts[0].Bindings[0].Appearance.IconPath, Is.EqualTo(expected));
            Assert.That(cleaned.Icons.Keys, Is.EqualTo(expected is null ? Array.Empty<string>() : [expected]));
        }
    }

    [Test]
    public void Clean_AppsToSwitchOn_KeepsNamesWithoutWindowTitles()
    {
        // Arrange
        var profile = Profile() with { AutoSwitchApps = ["Photoshop", "chrome | *My bank*"] };

        // Act
        var cleaned = Clean(profile);

        // Assert
        Assert.That(cleaned.Layouts[0].AutoSwitchApps, Is.EqualTo(new[] { "Photoshop" }));
    }

    [Test]
    public void Clean_Workflow_CleansItsNodes()
    {
        // Arrange
        var workflow = new Workflow
        {
            Nodes =
            [
                new WorkflowNode("a", WorkflowNodeKinds.Action, 0, 0) { Action = Action(("password", "x")) },
                new WorkflowNode("b", WorkflowNodeKinds.SetVariable, 0, 0) { Settings = new ActionSettings([new("value", OwnFile)]) },
            ],
        };
        var binding = Binding(Action()) with { ActionKind = ProfileActionKind.Workflow, Workflow = workflow };

        // Act
        var nodes = Clean(Profile(binding)).Layouts[0].Bindings[0].Workflow!.Nodes;

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(nodes[0].Action!.EffectiveSettings, Is.Empty);
            Assert.That(nodes[1].EffectiveSettings, Is.Empty);
        }
    }
}
