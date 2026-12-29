using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.NUnit;
using DeckHost.App.Assistant;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;

namespace DeckHost.UiTests;

/// <summary>The Ask DeckHost panel, from the question to the change on the deck, with the model's side scripted.</summary>
public sealed class AssistantTests
{
    private const string FirstKey = "key.0";
    private const string ApiKey = "sk-ant-test";
    private const string Counter = SystemPluginSet.BuiltInPluginId + ":builtin.counter";
    private const string Clock = SystemPluginSet.BuiltInPluginId + ":builtin.clock";
    private const string RunCommand = SystemPluginSet.SystemControlsPluginId + ":system.command";
    private const string DoneText = "Done.";

    /// <summary>Answers each request with the next scripted reply and keeps what was sent.</summary>
    private sealed class Model(params string[] replies) : HttpMessageHandler
    {
        private int _next;

        public List<JsonElement> Requests { get; } = [];

        public List<string> Keys { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Keys.AddRange(request.Headers.TryGetValues("x-api-key", out var keys) ? keys : []);
            if (Status != HttpStatusCode.OK)
            {
                return new HttpResponseMessage(Status) { Content = new StringContent("""{"type":"error","error":{"type":"authentication_error","message":"no"}}""", Encoding.UTF8, "application/json") };
            }

            Requests.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(replies[_next++], Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Event(string type, object data) => $"event: {type}\ndata: {JsonSerializer.Serialize(data)}\n\n";

    private static string Reply(string stop, string block) =>
        Event("message_start", new { type = "message_start", message = new { id = "msg_1", type = "message", role = "assistant", model = "test", content = Array.Empty<object>(), stop_reason = (string?)null, stop_sequence = (string?)null, usage = new { input_tokens = 1, output_tokens = 1 } } }) +
        block +
        Event("content_block_stop", new { type = "content_block_stop", index = 0 }) +
        Event("message_delta", new { type = "message_delta", delta = new { stop_reason = stop, stop_sequence = (string?)null }, usage = new { output_tokens = 1 } }) +
        Event("message_stop", new { type = "message_stop" });

    private static string Says(string text, string stop = "end_turn") => Reply(stop,
        Event("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = string.Empty } }) +
        Event("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } }));

    private static string Calls(string tool, object input, string stop = "tool_use") => Reply(stop,
        Event("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "toolu_1", name = tool, input = new { } } }) +
        Event("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = JsonSerializer.Serialize(input) } }));

    private static AssistantViewModel Chat(TestEditor editor, HttpMessageHandler model)
    {
        var path = Path.Combine(editor.Root, AssistantSettings.FileName);
        new AssistantSettings { Source = AssistantSource.Claude }.WithApiKey(ApiKey).Save(path);
        return new AssistantViewModel(editor.Host, editor.Main, path, model);
    }

    private static Task Ask(AssistantViewModel chat, string question = "Do it")
    {
        chat.Question = question;
        return chat.AskCommand.ExecuteAsync(null);
    }

    private static async Task<AssistantQuestionEntry> NextQuestion(AssistantViewModel chat)
    {
        while (true)
        {
            if (chat.Entries.OfType<AssistantQuestionEntry>().FirstOrDefault(static entry => entry.IsOpen) is { } open)
            {
                return open;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(10));
        }
    }

    private static JsonElement LastToolResult(Model model) => model.Requests[^1].GetProperty("messages").EnumerateArray().Last().GetProperty("content")[0];

    [AvaloniaTest]
    public async Task Ask_ModelSetsAKey_ShowsTheChangeAndTheAnswer()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var model = new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, action = Counter }), Says(DoneText));
        var chat = Chat(editor, model);

        // Act
        await Ask(chat);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Not.Null, () => string.Join("|", chat.Entries.OfType<AssistantProblemEntry>().Select(static entry => entry.Text)));
        Assert.That(chat.Entries.OfType<AssistantStepEntry>().Single().Text, Is.EqualTo("Key 1: Counter"));
        Assert.That(chat.Entries.OfType<AssistantAnswerEntry>().Single().Markdown, Is.EqualTo(DoneText));
        Assert.That(chat.IsWorking, Is.False);
    }

    [AvaloniaTest]
    public async Task Undo_AfterAnAnswer_TakesItsChangesAndPagesBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var model = new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, action = Counter }), Calls("add_page", new { layout = editor.Shown }), Says(DoneText));
        var chat = Chat(editor, model);
        await Ask(chat);

        // Act
        chat.Entries.OfType<AssistantUndoEntry>().Single().UndoCommand.Execute(null);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Null);
        Assert.That(editor.Main.SelectedProfile!.RootProfile.PageLayouts, Has.Count.EqualTo(1));
    }

    [AvaloniaTest]
    public async Task Undo_KeyChangedByHandSince_KeepsTheUsersChange()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var chat = Chat(editor, new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, action = Counter }), Says(DoneText)));
        await Ask(chat);
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, new() { Text = "Mine" });
        var undo = chat.Entries.OfType<AssistantUndoEntry>().Single();

        // Act
        undo.UndoCommand.Execute(null);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey)!.Appearance.Text, Is.EqualTo("Mine"));
        Assert.That(undo.Text, Does.Contain("you changed since"));
    }

    [AvaloniaTest]
    public async Task Ask_ModelPutsAProgramOnAKeyAndTheUserSaysNo_ChangesNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var model = new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, action = RunCommand, settings = new { program = "format-disk" } }), Says(DoneText));
        var chat = Chat(editor, model);

        // Act
        var asking = Ask(chat);
        var question = await NextQuestion(chat);
        question.RefuseCommand.Execute(null);
        await asking;

        // Assert
        Assert.That(question.Details, Does.Contain("format-disk"));
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Null);
        Assert.That(LastToolResult(model).GetProperty("is_error").GetBoolean(), Is.True);
    }

    [AvaloniaTest]
    public async Task Ask_ModelChangesOnlyTheProgramOfAKey_AsksTheUserToo()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        await editor.Main.SetControlAsync(editor.Shown, FirstKey, new() { Action = RunCommand });
        var chat = Chat(editor, new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, settings = new { program = "other" } }), Says(DoneText)));

        // Act
        var asking = Ask(chat);
        var question = await NextQuestion(chat);
        question.AllowCommand.Execute(null);
        await asking;

        // Assert
        Assert.That(question.Details, Does.Contain("other"));
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey)!.Action.EffectiveSettings.Get("program"), Is.EqualTo("other"));
    }

    [AvaloniaTest]
    public async Task Ask_StoppedWhileItWaitsForAYes_AnswersTheCallSoTheChatCanGoOn()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var model = new Model(Calls("press_control", new { device = "test.edited", control = FirstKey }), Says(DoneText));
        var chat = Chat(editor, model);
        var asking = Ask(chat);
        await NextQuestion(chat);

        // Act
        chat.StopCommand.Execute(null);
        await asking;
        await Ask(chat, "Something else");

        // Assert
        var messages = model.Requests[^1].GetProperty("messages").EnumerateArray().ToList();
        Assert.That(messages[2].GetProperty("content")[0].GetProperty("type").GetString(), Is.EqualTo("tool_result"));
        Assert.That(chat.Entries.OfType<AssistantAnswerEntry>().Single().Text, Is.EqualTo(DoneText));
    }

    [AvaloniaTest]
    public async Task Ask_AnswerCutOffInACall_DoesNotRunIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var chat = Chat(editor, new Model(Calls("set_control", new { layout = editor.Shown, control = FirstKey, action = Counter }, stop: "max_tokens")));

        // Act
        await Ask(chat);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Null);
        Assert.That(chat.Entries.OfType<AssistantProblemEntry>().Single().Text, Does.Contain("cut off"));
    }

    [AvaloniaTest]
    public async Task Ask_AWrongKey_SaysWhereToCheckIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var chat = Chat(editor, new Model { Status = HttpStatusCode.Unauthorized });

        // Act
        await Ask(chat);

        // Assert
        Assert.That(chat.Entries.OfType<AssistantProblemEntry>().Single().Text, Does.Contain("API key").And.Contain("Connection"));
    }

    [AvaloniaTest]
    public async Task Ask_SecondQuestion_SendsTheWholeConversationUnchanged()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var model = new Model(Calls("find_actions", new { search = "clock" }), Says(DoneText), Says(DoneText));
        var chat = Chat(editor, model);

        // Act
        await Ask(chat, "First");
        await Ask(chat, "Second");

        // Assert
        var before = model.Requests[1].GetProperty("messages").EnumerateArray().Select(static message => message.GetRawText()).ToList();
        var after = model.Requests[2].GetProperty("messages").EnumerateArray().Select(static message => message.GetRawText()).ToList();
        Assert.That(after.Take(before.Count), Is.EqualTo(before));
        Assert.That(LastToolResultText(model.Requests[1]), Does.Contain(Clock));
    }

    private static string LastToolResultText(JsonElement request) => request.GetProperty("messages").EnumerateArray().Last().GetProperty("content")[0].GetProperty("content")[0].GetProperty("text").GetString()!;

    [AvaloniaTest]
    public async Task Ask_LocalModel_SendsNoKeyOfTheUserAndNoPictureTool()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var path = Path.Combine(editor.Root, AssistantSettings.FileName);
        new AssistantSettings { Source = AssistantSource.Local, LocalModel = "small" }.WithApiKey(ApiKey).Save(path);
        var model = new Model(Says(DoneText));
        var chat = new AssistantViewModel(editor.Host, editor.Main, path, model);

        // Act
        await Ask(chat);

        // Assert
        Assert.That(model.Keys, Has.None.EqualTo(ApiKey));
        Assert.That(model.Requests.Single().GetProperty("tools").EnumerateArray().Select(static tool => tool.GetProperty("name").GetString()), Has.None.EqualTo("see_control"));
    }

    [AvaloniaTest]
    public async Task Connect_KeyThatIsRefused_StaysOnTheFormAndSavesNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var path = Path.Combine(editor.Root, AssistantSettings.FileName);
        var chat = new AssistantViewModel(editor.Host, editor.Main, path, new Model { Status = HttpStatusCode.Unauthorized }) { ApiKey = ApiKey };

        // Act
        await chat.ConnectCommand.ExecuteAsync(null);

        // Assert
        Assert.That(chat.SetupProblem, Does.Contain("API key"));
        Assert.That(chat.IsSettingUp, Is.True);
        Assert.That(File.Exists(path), Is.False);
    }
}
