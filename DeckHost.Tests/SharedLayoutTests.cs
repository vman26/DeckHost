using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Sharing;

namespace DeckHost.Tests;

public sealed class SharedLayoutTests
{
    private const string Icon = "icons/mdi/play.svg";
    private const string PlainSvg = """<svg xmlns="http://www.w3.org/2000/svg"><path d="M0 0h1"/></svg>""";

    private static ActionReference Action(string setting = "x") => new("p", "P", "p.run", "Run", InputCapabilities.Press, OutputCapabilities.None, new ActionSettings([new("value", setting)]));

    private static SharedLayout Layout(ControlBinding? binding = null) => new()
    {
        Name = "Mine",
        Layouts = [new DeviceProfile("layout.1", "Mine", string.Empty, [binding ?? new ControlBinding("key.0", ProfileActionKind.Single, Action(), new ControlAppearance(), [])])],
    };

    private static SharedLayout Read(object layout) => SharedLayoutReader.Read(JsonSerializer.SerializeToElement(layout, SharedLayout.Json));

    [Test]
    public void ToCode_Unpacked_IsTheSameLayout()
    {
        // Arrange
        var code = Layout().ToCode();
        using var zlib = new ZLibStream(new MemoryStream(System.Buffers.Text.Base64Url.DecodeFromChars(code.AsSpan(SharedLayout.CodePrefix.Length))), CompressionMode.Decompress);

        // Act
        var read = SharedLayoutReader.Read(JsonDocument.Parse(zlib).RootElement);

        // Assert
        Assert.That(read.Layouts[0].Bindings[0].Action.EffectiveSettings.Get("value"), Is.EqualTo("x"));
    }

    [Test]
    public void Read_PicturesAndUnknownIcons_ArePointedAtNowhere()
    {
        // Arrange
        var look = new ControlAppearance("Go", @"\\evil\x.png") { IconPath = @"\\evil\x.svg" };
        var layout = Layout(new ControlBinding("key.0", ProfileActionKind.Single, Action(), look, []));

        // Act
        var read = Read(layout).Layouts[0].Bindings[0].Appearance;

        // Assert
        Assert.That(read, Is.EqualTo(new ControlAppearance("Go")));
    }

    [Test]
    [TestCase(Icon, PlainSvg, true)]
    [TestCase("icons/../../x.svg", PlainSvg, false)]
    [TestCase(Icon, """<svg xmlns="http://www.w3.org/2000/svg"><image href="file:///x"/></svg>""", false)]
    [TestCase(Icon, """<svg xmlns="http://www.w3.org/2000/svg"><path style="fill:url(http://x)"/></svg>""", false)]
    [TestCase(Icon, """<!DOCTYPE svg [<!ENTITY a "b">]><svg xmlns="http://www.w3.org/2000/svg"/>""", false)]
    public void Read_Icons_KeepsOnlyPlainOnes(string path, string svg, bool isKept)
    {
        // Act
        var read = Read(Layout() with { Icons = new Dictionary<string, string> { [path] = svg } });

        // Assert
        Assert.That(read.Icons!.ContainsKey(path), Is.EqualTo(isKept));
    }

    [Test]
    [TestCase(@"\\evil\share\x")]
    [TestCase("//evil/share")]
    [TestCase("file://evil/x")]
    public void Read_FileOnANetworkShare_IsLeftOut(string value)
    {
        // Act
        var read = Read(Layout(new ControlBinding("key.0", ProfileActionKind.Single, Action(value), new ControlAppearance(), [])));

        // Assert
        Assert.That(read.Layouts[0].Bindings[0].Action.EffectiveSettings, Is.Empty);
    }

    [Test]
    [TestCase(WorkflowTriggers.Down, false)]
    [TestCase(WorkflowTriggers.Webhook, true)]
    public void Read_WorkflowThatStartsByItself_ComesTurnedOff(string trigger, bool isOff)
    {
        // Arrange
        var workflow = new Workflow { Nodes = [new WorkflowNode("a", WorkflowNodeKinds.Trigger, 0, 0) { Settings = new ActionSettings([new(WorkflowKeys.On, trigger)]) }] };
        var binding = new ControlBinding("key.0", ProfileActionKind.Workflow, Action(), new ControlAppearance(), []) { Workflow = workflow };

        // Act
        var read = Read(Layout(binding));

        // Assert
        Assert.That(read.Layouts[0].Bindings[0].Workflow!.IsOff, Is.EqualTo(isOff));
    }

    [Test]
    public void ReadCatalog_OneThatCantBeRead_KeepsTheOthers()
    {
        // Arrange
        var good = JsonSerializer.Serialize(Layout(), SharedLayout.Json);
        var newer = JsonSerializer.Serialize(Layout() with { Version = SharedLayout.CurrentVersion + 1 }, SharedLayout.Json);
        using var json = new MemoryStream(Encoding.UTF8.GetBytes($$"""{"layouts":[{"name":"half"},5,{{newer}},{{good}}]}"""));

        // Act
        var read = SharedLayoutReader.ReadCatalog(json);

        // Assert
        Assert.That(read.Select(static layout => layout.Name), Is.EqualTo(new[] { "Mine" }));
    }

    [Test]
    public async Task LoadAsync_NoListYet_IsEmpty()
    {
        // Arrange
        using var http = new HttpClient(new Answer(HttpStatusCode.NotFound));

        // Act
        var layouts = await new SharedLayoutCatalog(http).LoadAsync();

        // Assert
        Assert.That(layouts, Is.Empty);
    }

    [Test]
    [TestCase(10, true)]
    [TestCase(SharedLayoutCatalog.LongestAddress, false)]
    public void ShareAddress_LongCode_IsPastedInstead(int length, bool hasCode)
    {
        // Act
        var (address, inAddress) = SharedLayoutCatalog.ShareAddress(Layout() with { Description = "A & B" }, new string('x', length));

        // Assert
        using (Assert.EnterMultipleScope())
        {
            Assert.That(inAddress, Is.EqualTo(hasCode));
            Assert.That(address, Has.Length.LessThanOrEqualTo(SharedLayoutCatalog.LongestAddress).And.Contain("description=A%20%26%20B"));
        }
    }

    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(status));
    }
}
