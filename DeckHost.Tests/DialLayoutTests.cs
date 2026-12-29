using DeckHost.Contracts;
using DeckHost.Contracts.Models;
using DeckHost.Core.Rendering;
using DeckHost.Core.State;
using DeckHost.Core.StreamDeck;
using SkiaSharp;
using System.Text.Json.Nodes;

namespace DeckHost.Tests;

/// <summary>The layouts of Stream Deck + dial actions: what a plugin sends, and what is drawn of it.</summary>
public sealed class DialLayoutTests : IDisposable
{
    private const string DeviceId = "dev";
    private const string KnobId = "encoder.0";
    private const string PluginUuid = "com.deckhost.dial";
    private const string Red = "#FF0000";
    private const string Lime = "lime";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"deckhost-dial-{Guid.NewGuid():N}");
    private readonly VariableStore _variables = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    // ---------------------------------------------------------------- what the plugin sent

    [Test]
    public void Merge_APartialUpdate_KeepsTheOtherItemsAndProperties()
    {
        // Arrange
        var feedback = DialFeedback.Merge(null, Json("""{ "title": "Volume", "value": { "value": "42%", "color": "red" } }"""));

        // Act
        feedback = DialFeedback.Merge(feedback, Json("""{ "value": 55 }"""));

        // Assert
        var scene = Scene("$A1", feedback);
        Assert.That((Item(scene, "title").Value, Item(scene, "value").Value, Item(scene, "value").Color), Is.EqualTo(("Volume", "55", (SKColor?)SKColors.Red)));
    }

    [Test]
    public void Merge_NoUpdate_KeepsTheFeedback()
    {
        // Arrange
        var feedback = DialFeedback.Merge(null, Json("""{ "value": 1 }"""));

        // Act
        var merged = DialFeedback.Merge(feedback, null);

        // Assert
        Assert.That(merged, Is.SameAs(feedback));
    }

    [Test]
    public void WithLayout_AnotherLayout_KeepsValuesAndDropsLooks()
    {
        // Arrange
        var feedback = DialFeedback.Merge(new DialFeedback("$A1"), Json("""{ "value": { "value": "42%", "color": "red" } }"""));

        // Act
        var switched = feedback.WithLayout("$B1");

        // Assert
        var value = Item(Scene("$B1", switched), "value");
        Assert.That((switched.Layout, value.Value, value.Color), Is.EqualTo(("$B1", "42%", (SKColor?)null)));
    }

    [Test]
    public void WithLayout_TheSameLayout_ChangesNothing()
    {
        // Arrange
        var feedback = DialFeedback.Merge(new DialFeedback("$A1"), Json("""{ "value": 1 }"""));

        // Act
        var same = feedback.WithLayout("$A1");

        // Assert
        Assert.That(same, Is.SameAs(feedback));
    }

    [Test]
    public void WithoutLongValues_ABigPicture_IsLeftOut()
    {
        // Arrange
        var feedback = DialFeedback.Merge(null, Json("""{ "icon": "0123456789", "value": "1" }"""));

        // Act
        var kept = feedback.WithoutLongValues(length: 5);

        // Assert
        Assert.That((kept.Items!["icon"].Count, kept.Items["value"].Count), Is.EqualTo((0, 1)));
    }

    // ---------------------------------------------------------------- layouts

    [TestCase("$X1", "title,icon")]
    [TestCase("$A0", "full-canvas,title,canvas")]
    [TestCase("$A1", "title,icon,value")]
    [TestCase("$B1", "title,icon,value,indicator")]
    [TestCase("$B2", "title,icon,value,indicator")]
    [TestCase("$C1", "title,icon1,icon2,indicator1,indicator2")]
    public void FindBuiltIn_AStreamDeckLayout_HasItsItems(string name, string keys)
    {
        // Act
        var layout = DialLayout.FindBuiltIn(name)!;

        // Assert
        Assert.That(string.Join(',', layout.Items.Select(static item => item.Key)), Is.EqualTo(keys));
    }

    [TestCase("""{ "indicator": 1, "value": 1 }""", "$B1")]
    [TestCase("""{ "value": 1 }""", "$A1")]
    [TestCase("""{ "indicator2": 1 }""", "$C1")]
    [TestCase("""{ "full-canvas": "x" }""", "$A0")]
    [TestCase("""{ "title": "x" }""", "$X1")]
    public void BestFor_WhatAPluginSends_IsTheLayoutWithThoseItems(string feedback, string expected)
    {
        // Act
        var layout = DialLayout.BestFor(DialFeedback.Merge(null, Json(feedback)));

        // Assert
        Assert.That(layout.Id, Is.EqualTo(expected));
    }

    [Test]
    public void Parse_AFileWithCommentsAndABrokenItem_KeepsTheGoodItems()
    {
        // Arrange
        const string File = """
            { // made by hand
              "id": "x", "items": [
                { "key": "a", "type": "text", "rect": [0, 0, 100, 20] },
                { "key": "b", "type": "text", "rect": [0, 0] },
                { "key": "c", "type": "hologram", "rect": [0, 0, 1, 1] },
              ] }
            """;

        // Act
        var layout = DialLayout.Parse(File, "x.json", "Encoder")!;

        // Assert
        Assert.That(Expect.Single(layout.Items).Key, Is.EqualTo("a"));
    }

    [TestCase("not json")]
    [TestCase("[]")]
    [TestCase("""{ "items": [] }""")]
    public void Parse_AFileWithoutItems_IsNull(string file)
    {
        // Act
        var layout = DialLayout.Parse(file, "x.json", "Encoder");

        // Assert
        Assert.That(layout, Is.Null);
    }

    [Test]
    public void Parse_ForTheNeoInfoBar_HasItsSize()
    {
        // Act
        var layout = DialLayout.Parse("""{ "items": [ { "key": "a", "type": "text", "rect": [0, 0, 100, 20] } ] }""", "x.json", "Neo")!;

        // Assert
        Assert.That(layout.Size, Is.EqualTo(new SKSizeI(232, 50)));
    }

    // ---------------------------------------------------------------- filled layouts

    [TestCase("""{ "indicator": 42 }""", 0.42)]
    [TestCase("""{ "indicator": { "value": "130" } }""", 1)]
    [TestCase("""{ "indicator": { "value": 5, "range": { "min": 0, "max": 20 } } }""", 0.25)]
    [TestCase("""{ "indicator": null }""", null)]
    public void Create_ABar_HasItsLevel(string feedback, double? expected)
    {
        // Act
        var scene = Scene("$B1", DialFeedback.Merge(null, Json(feedback)));

        // Assert
        Assert.That(Item(scene, "indicator").Level, Is.EqualTo(expected));
    }

    [Test]
    public void Create_APictureThatDidNotChange_IsNotLoadedAgain()
    {
        // Arrange
        var loads = 0;
        byte[] Load(string source, int size)
        {
            loads++;
            return [1];
        }

        var layout = DialLayout.FindBuiltIn("$B1")!;
        var feedback = DialFeedback.Merge(null, Json("""{ "icon": "a.png", "indicator": 1 }"""));
        var first = DialScene.Create(layout, feedback, Load);

        // Act
        DialScene.Create(layout, DialFeedback.Merge(feedback, Json("""{ "indicator": 2 }""")), Load, first);

        // Assert
        Assert.That(loads, Is.EqualTo(1));
    }

    [Test]
    public void ParseBrush_AGradient_HasItsStopsInOrder()
    {
        // Act
        var brush = DialBrush.Parse("1:#00ff00,0:#ff0000,0.5:yellow")!;

        // Assert
        Assert.That(brush.Colors, Is.EqualTo(new[] { SKColors.Red, SKColors.Yellow, SKColors.Lime }));
    }

    [TestCase("nonsense")]
    [TestCase("0:red,oops")]
    [TestCase("")]
    public void ParseBrush_SomethingElse_IsNull(string text)
    {
        // Act
        var brush = DialBrush.Parse(text);

        // Assert
        Assert.That(brush, Is.Null);
    }

    // ---------------------------------------------------------------- drawing

    [Test]
    public void Draw_ABar_FillsItUpToItsLevel()
    {
        // Arrange (the bar runs from x 76 to 184)
        var scene = Scene("$B1", DialFeedback.Merge(null, Json($$"""{ "indicator": { "value": 50, "bar_fill_c": "{{Red}}", "bar_bg_c": "{{Lime}}" } }""")));

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That((picture.GetPixel(100, 80), picture.GetPixel(160, 80)), Is.EqualTo((SKColors.Red, SKColors.Lime)));
    }

    [Test]
    public void Draw_ABarFilledFromTheMiddle_LeavesTheStartEmpty()
    {
        // Arrange
        var scene = Scene("$B1", DialFeedback.Merge(null, Json($$"""{ "indicator": { "value": 75, "subtype": 1, "bar_fill_c": "{{Red}}", "bar_bg_c": "{{Lime}}" } }""")));

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That((picture.GetPixel(100, 80), picture.GetPixel(145, 80), picture.GetPixel(175, 80)), Is.EqualTo((SKColors.Lime, SKColors.Red, SKColors.Lime)));
    }

    [Test]
    public void Draw_AnIconFromThePlugin_IsInItsPlace()
    {
        // Arrange
        var scene = Scene("$A1", DialFeedback.Merge(null, Json("""{ "icon": "icon.png" }""")), Square(SKColors.Red));

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That((picture.GetPixel(40, 64), picture.GetPixel(100, 64)), Is.EqualTo((SKColors.Red, SKColors.Black)));
    }

    [Test]
    public void Draw_AnIconThePluginDidNotSend_IsTheActionsImage()
    {
        // Arrange
        var scene = Scene("$A1", null);

        // Act
        using var picture = Draw(200, 100, scene, new DialContent("Title", Square(SKColors.Red)));

        // Assert
        Assert.That(picture.GetPixel(40, 64), Is.EqualTo(SKColors.Red));
    }

    [Test]
    public void Draw_OnAZoneOfAnotherShape_FitsTheWholeLayout()
    {
        // Arrange (the N4 Pro's zones: 176×112 shows 200×100 as 176×88, 12 px from the top)
        var scene = Layout("""{ "key": "a", "type": "pixmap", "rect": [0, 0, 200, 100], "background": "#FF0000" }""");

        // Act
        using var picture = Draw(176, 112, scene);

        // Assert
        Assert.That((picture.GetPixel(88, 5), picture.GetPixel(2, 56), picture.GetPixel(173, 56)), Is.EqualTo((SKColors.Black, SKColors.Red, SKColors.Red)));
    }

    [Test]
    public void Draw_ItemsOnTopOfEachOther_FollowTheirOrder()
    {
        // Arrange
        var scene = Layout("""
            { "key": "top", "type": "pixmap", "rect": [0, 0, 50, 50], "background": "#FF0000", "zOrder": 2 },
            { "key": "below", "type": "pixmap", "rect": [0, 0, 50, 50], "background": "lime", "zOrder": 1 }
            """);

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That(picture.GetPixel(25, 25), Is.EqualTo(SKColors.Red));
    }

    [Test]
    public void Draw_ADisabledItem_IsNotShown()
    {
        // Arrange
        var scene = Layout("""{ "key": "a", "type": "pixmap", "rect": [0, 0, 200, 100], "background": "#FF0000", "enabled": false }""");

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That(picture.GetPixel(100, 50), Is.EqualTo(SKColors.Black));
    }

    [Test]
    public void Draw_AHalfTransparentItem_IsBlended()
    {
        // Arrange
        var scene = Layout("""{ "key": "a", "type": "pixmap", "rect": [0, 0, 200, 100], "background": "#FF0000", "opacity": 0.5 }""");

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That((int)picture.GetPixel(100, 50).Red, Is.EqualTo(128).Within(2));
    }

    [TestCase("clip")]
    [TestCase("ellipsis")]
    [TestCase("fade")]
    public void Draw_ATextThatIsTooLong_StaysInItsRect(string overflow)
    {
        // Arrange
        var scene = Layout($$"""{ "key": "a", "type": "text", "rect": [20, 20, 60, 30], "value": "A text that is much too long", "text-overflow": "{{overflow}}" }""");

        // Act
        using var picture = Draw(200, 100, scene);

        // Assert
        Assert.That((HasInk(picture, new SKRectI(20, 20, 80, 50)), HasInk(picture, new SKRectI(81, 0, 200, 100))), Is.EqualTo((true, false)));
    }

    [Test]
    public void Draw_TheTitle_TakesTheUsersColor()
    {
        // Arrange
        var scene = Layout("""{ "key": "title", "type": "text", "rect": [0, 0, 200, 100], "color": "lime", "font": { "size": 60, "weight": 900 } }""");

        // Act
        using var picture = Draw(200, 100, scene, new DialContent("HHH"), context => context.TextStyle = new TextStyle(Color: Red));

        // Assert
        Assert.That((picture.Pixels.Contains(SKColors.Red), picture.Pixels.Contains(SKColors.Lime)), Is.EqualTo((true, false)));
    }

    [Test]
    public void Draw_InAStrip_ShowsTheBarAlongTheBottom()
    {
        // Arrange
        var scene = Scene("$B1", DialFeedback.Merge(null, Json($$"""{ "value": "42%", "indicator": { "value": 100, "bar_fill_c": "{{Red}}" } }""")));

        // Act
        using var picture = DrawStrip(176, 36, scene);

        // Assert
        Assert.That((picture.GetPixel(88, 31), HasInk(picture, new SKRectI(0, 0, 176, 26))), Is.EqualTo((SKColors.Red, true)));
    }

    [Test]
    public void Draw_AStripThePluginDrawsItself_IsShownSmallInAStrip()
    {
        // Arrange
        var scene = Scene("$A0", DialFeedback.Merge(null, Json("""{ "full-canvas": "strip.png" }""")), Square(SKColors.Red));

        // Act
        using var picture = DrawStrip(176, 36, scene);

        // Assert
        Assert.That(picture.GetPixel(88, 30), Is.EqualTo(SKColors.Red));
    }

    // ---------------------------------------------------------------- the whole way

    [Test]
    public async Task Render_APluginWithItsOwnLayoutFile_DrawsWhatItSends()
    {
        // Arrange
        Assume.That(NodeJs.IsAvailable, "Node.js isn't installed on this machine; the protocol can't be exercised end to end");
        var manifest = StreamDeckManifest.Load(WritePlugin());
        using var runtime = new StreamDeckRuntime(Path.Combine(_root, "data"), Path.Combine(_root, "logs"), static (_, _) => { });
        var action = Expect.Single(runtime.CreatePlugin(manifest).Actions);
        runtime.Start(manifest);
        action.OnAppear(new ActionContext(DeviceId, KnobId, _variables));

        // Act
        var color = SKColors.Black;
        for (var attempt = 0; attempt < 150 && color != SKColors.Red; attempt++)
        {
            await Task.Delay(100);
            using var picture = Render(200, 100, action.Render);
            color = picture.GetPixel(190, 90);
        }

        // Assert
        Assert.That(color, Is.EqualTo(SKColors.Red));
    }

    private string WritePlugin()
    {
        var directory = Path.Combine(_root, PluginUuid + ".sdPlugin");
        Directory.CreateDirectory(Path.Combine(directory, "layouts"));
        File.WriteAllText(Path.Combine(directory, "manifest.json"), $$"""
            {
              "Name": "Dial", "Version": "1.0", "CodePath": "plugin.js", "SDKVersion": 2,
              "Actions": [ { "Name": "Dial", "UUID": "{{PluginUuid}}.action", "States": [ { "Title": "" } ], "Controllers": [ "Encoder" ], "Encoder": { "layout": "$A1" } } ],
              "OS": [ { "Platform": "windows" }, { "Platform": "mac" }, { "Platform": "linux" } ]
            }
            """);
        File.WriteAllText(Path.Combine(directory, "layouts", "own.json"), """{ "id": "own", "items": [ { "key": "corner", "type": "bar", "rect": [150, 80, 50, 20], "border_w": 0, "subtype": 0, "value": 0 } ] }""");
        File.WriteAllText(Path.Combine(directory, "plugin.js"), """
            const args = process.argv.slice(2);
            const value = name => args[args.indexOf(name) + 1];
            const socket = new WebSocket(`ws://127.0.0.1:${value('-port')}`);
            socket.onopen = () => socket.send(JSON.stringify({ event: value('-registerEvent'), uuid: value('-pluginUUID') }));
            socket.onmessage = message => {
              const data = JSON.parse(message.data);
              if (data.event !== 'willAppear') return;
              socket.send(JSON.stringify({ event: 'setFeedbackLayout', context: data.context, payload: { layout: 'layouts/own.json' } }));
              socket.send(JSON.stringify({ event: 'setFeedback', context: data.context, payload: { corner: { value: 100, bar_fill_c: '#FF0000' } } }));
            };
            """);
        return directory;
    }

    // ---------------------------------------------------------------- helpers

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static DialItem Item(DialScene scene, string key) => scene.Items.Single(item => item.Key == key);

    private static DialScene Scene(string layout, DialFeedback? feedback, byte[]? picture = null) =>
        DialScene.Create(DialLayout.FindBuiltIn(layout)!, feedback, (_, _) => picture);

    private static DialScene Layout(string items) =>
        DialScene.Create(DialLayout.Parse($$"""{ "items": [ {{items}} ] }""", "x.json", "Encoder")!, null, static (_, _) => null);

    private static byte[] Square(SKColor color)
    {
        using var bitmap = new SKBitmap(48, 48);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static bool HasInk(SKBitmap picture, SKRectI area)
    {
        for (var y = area.Top; y < area.Bottom; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                if (picture.GetPixel(x, y) != SKColors.Black)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private SKBitmap Draw(int width, int height, DialScene scene, DialContent? content = null, Action<SkiaRenderContext>? prepare = null) => Render(width, height, context =>
    {
        prepare?.Invoke(context);
        DialRenderer.Draw(context, scene, content ?? new DialContent(null));
    });

    private SKBitmap DrawStrip(int width, int height, DialScene scene) => Render(width, height, context =>
        context.DrawRegion(0, 0, width, height, KnobId, null, compact: true, region => DialRenderer.Draw(region, scene, new DialContent("Volume"))));

    private SKBitmap Render(int width, int height, Action<SkiaRenderContext> draw)
    {
        using var resources = new SkiaDrawingResources();
        var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        draw(new SkiaRenderContext(canvas, width, height, DeviceId, KnobId, _variables, resources));
        canvas.Flush();
        return bitmap;
    }
}
