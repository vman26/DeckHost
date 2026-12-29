using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.Assistant;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;

namespace DeckHost.UiTests;

/// <summary>The Ask DeckHost panel with every service other than Claude: each one's own way to ask and answer, scripted.</summary>
public sealed class AssistantServicesTests
{
    private const string FirstKey = "key.0";
    private const string SecondKey = "key.1";
    private const string ApiKey = "secret-key";
    private const string ModelName = "some-model";
    private const string Counter = SystemPluginSet.BuiltInPluginId + ":builtin.counter";
    private const string DoneText = "Done.";
    private const string LocalServer = "http://localhost:11434";

    /// <summary>A service: a list of models, and the next scripted reply to each question.</summary>
    private sealed class Service(params string[] replies) : HttpMessageHandler
    {
        private int _next;

        public string Models { get; init; } = $$"""{"data":[{"id":"{{ModelName}}"}]}""";

        public List<JsonElement> Requests { get; } = [];

        public List<string> Addresses { get; } = [];

        public List<string?> Keys { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Addresses.Add(request.RequestUri!.ToString());
            Keys.Add(request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Models) };
            }

            Requests.Add(JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken)).RootElement);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(replies[_next++], Encoding.UTF8, "text/event-stream") };
        }
    }

    private static string Stream(params object[] parts) => string.Concat(parts.Select(static part => $"data: {(part as string ?? JsonSerializer.Serialize(part))}\n\n"));

    // ---- Chat Completions

    private static object Delta(object delta, string? finish = null) => new { choices = new[] { new { index = 0, delta, finish_reason = finish } } };

    private static object Call(int index, string? id, string? name, string arguments, object? extra = null) =>
        new { tool_calls = new[] { new { index, id, type = "function", function = new { name, arguments }, extra_content = extra } } };

    private static string ChatSays(string text) => Stream(Delta(new { role = "assistant", content = text[..2] }), Delta(new { content = text[2..] }), Delta(new { }, "stop"), "[DONE]");

    private static string SetKey(TestEditor editor, string control = FirstKey) => JsonSerializer.Serialize(new { layout = editor.Shown, control, action = Counter });

    // ---- Responses

    private static string ResponsesCalls(string name, string arguments) => Stream(
        new { type = "response.output_item.done", item = new { type = "reasoning", id = "rs_1", summary = Array.Empty<object>(), encrypted_content = "sealed" } },
        new { type = "response.output_item.done", item = new { type = "function_call", id = "fc_1", call_id = "call_1", name, arguments } },
        new { type = "response.completed", response = new { status = "completed", incomplete_details = (object?)null, error = (object?)null } });

    private static string ResponsesSays(string text) => Stream(
        new { type = "response.output_text.delta", delta = text },
        new { type = "response.output_item.done", item = new { type = "message", id = "msg_1", role = "assistant", content = new[] { new { type = "output_text", text } } } },
        new { type = "response.completed", response = new { status = "completed" } });

    private static AssistantViewModel Chat(TestEditor editor, string service, HttpMessageHandler handler)
    {
        var path = Path.Combine(editor.Root, AssistantSettings.FileName);
        new AssistantSettings().With(service, ApiKey, ModelName, AiService.Find(service)!.HasAddress ? "https://ai.example/v1" : null).Save(path);
        return new AssistantViewModel(editor.Host, editor.Main, path, handler);
    }

    private static Task Ask(AssistantViewModel chat)
    {
        chat.Question = "Do it";
        return chat.AskCommand.ExecuteAsync(null);
    }

    private static string Problems(AssistantViewModel chat) => string.Join('|', chat.Entries.OfType<AssistantProblemEntry>().Select(static entry => entry.Text));

    private static IEnumerable<string> OtherServices => AiService.All.Where(static service => service.Protocol != AiProtocol.Claude).Select(static service => service.Id);

    [AvaloniaTest]
    [TestCaseSource(nameof(OtherServices))]
    public async Task Ask_EveryService_SetsTheKeyAndShowsTheAnswer(string id)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var isResponses = AiService.Find(id)!.Protocol == AiProtocol.Responses;
        var service = isResponses
            ? new Service(ResponsesCalls("set_control", SetKey(editor)), ResponsesSays(DoneText))
            : new Service(Stream(Delta(Call(0, "c1", "set_control", SetKey(editor))), Delta(new { }, "tool_calls"), "[DONE]"), ChatSays(DoneText));
        var chat = Chat(editor, id, service);

        // Act
        await Ask(chat);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(FirstKey), Is.Not.Null, () => Problems(chat));
        Assert.That(chat.Entries.OfType<AssistantAnswerEntry>().Single().Text, Is.EqualTo(DoneText));
        Assert.That(service.Addresses[0], Does.EndWith(isResponses ? "/responses" : "/chat/completions"));
    }

    [AvaloniaTest]
    public async Task Ask_ChatServiceAddsASignatureAndReasoning_SendsBothBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service(
            Stream(
                Delta(new { role = "assistant", reasoning_content = "Let me " }),
                Delta(new { reasoning_content = "look." }),
                Delta(Call(0, "c1", "list_layouts", string.Empty, new { google = new { thought_signature = "signed" } })),
                Delta(new { }, "tool_calls"),
                "[DONE]"),
            ChatSays(DoneText));

        // Act
        await Ask(Chat(editor, "gemini", service));

        // Assert
        var answer = service.Requests[1].GetProperty("messages")[2];
        Assert.That(answer.GetProperty("reasoning_content").GetString(), Is.EqualTo("Let me look."));
        Assert.That(answer.GetProperty("tool_calls")[0].GetProperty("extra_content").GetProperty("google").GetProperty("thought_signature").GetString(), Is.EqualTo("signed"));
    }

    [AvaloniaTest]
    public async Task Ask_ChatServiceSendsACallInPiecesAndASecondWithTheSameIndex_RunsBoth()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var first = SetKey(editor);
        var service = new Service(
            Stream(
                Delta(Call(0, "c1", "set_control", first[..10])),
                Delta(Call(0, null, null, first[10..])),
                Delta(Call(0, "c2", "set_control", SetKey(editor, SecondKey))),
                Delta(new { }, "stop"),
                "[DONE]"),
            ChatSays(DoneText));
        var chat = Chat(editor, "gemini", service);

        // Act
        await Ask(chat);

        // Assert
        Assert.That(new[] { FirstKey, SecondKey }.Select(editor.Main.SelectedProfile!.GetModel), Has.None.Null, () => Problems(chat));
        Assert.That(service.Requests[1].GetProperty("messages").EnumerateArray().Skip(3).Select(static message => message.GetProperty("tool_call_id").GetString()), Is.EqualTo(new[] { "c1", "c2" }));
    }

    [AvaloniaTest]
    public async Task Ask_ModelWritesBrokenInput_TellsTheModelAndGoesOn()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service(Stream(Delta(Call(0, "c1", "set_control", "{ layout:")), Delta(new { }, "tool_calls"), "[DONE]"), ChatSays(DoneText));
        var chat = Chat(editor, AiService.LocalId, service);

        // Act
        await Ask(chat);

        // Assert
        Assert.That(service.Requests[1].GetProperty("messages")[3].GetProperty("content").GetString(), Does.StartWith("Error:"));
        Assert.That(chat.Entries.OfType<AssistantAnswerEntry>().Single().Text, Is.EqualTo(DoneText));
    }

    [AvaloniaTest]
    [TestCase("length", "cut off")]
    [TestCase("content_filter", "declined")]
    public async Task Ask_ChatServiceEndsEarly_SaysWhy(string finish, string expected)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var chat = Chat(editor, "mistral", new Service(Stream(Delta(new { content = "Well" }, finish), "[DONE]")));

        // Act
        await Ask(chat);

        // Assert
        Assert.That(Problems(chat), Does.Contain(expected));
    }

    [AvaloniaTest]
    public async Task Ask_ServiceReportsAnErrorHalfWay_ShowsItsReason()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var chat = Chat(editor, "openrouter", new Service(Stream(new { error = new { code = 502, message = "Provider disconnected" } })));

        // Act
        await Ask(chat);

        // Assert
        Assert.That(Problems(chat), Does.Contain("Provider disconnected"));
    }

    [AvaloniaTest]
    public async Task Ask_OpenAi_StoresNothingThereAndSendsTheReasoningBack()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service(ResponsesCalls("list_layouts", "{}"), ResponsesSays(DoneText));

        // Act
        await Ask(Chat(editor, AiService.OpenAiId, service));

        // Assert
        var input = service.Requests[1].GetProperty("input").EnumerateArray().ToList();
        Assert.That(service.Requests[0].GetProperty("store").GetBoolean(), Is.False);
        Assert.That(input[1].GetProperty("encrypted_content").GetString(), Is.EqualTo("sealed"));
        Assert.That(input[^1].GetProperty("call_id").GetString(), Is.EqualTo("call_1"));
    }

    [AvaloniaTest]
    [TestCase(AiService.OpenAiId, true)]
    [TestCase("gemini", false)]
    public async Task Ask_PicturesOnlyWhereTheServiceTakesThem_AndPlainToolInputs(string id, bool pictures)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service(pictures ? ResponsesSays(DoneText) : ChatSays(DoneText));

        // Act
        await Ask(Chat(editor, id, service));

        // Assert
        var tools = service.Requests.Single().GetProperty("tools").GetRawText();
        Assert.That(tools.Contains("\"see_control\"", StringComparison.Ordinal), Is.EqualTo(pictures));
        Assert.That(tools, Does.Not.Contain("\"null\"").And.Not.Contain("$ref"));
    }

    private static AssistantViewModel Form(TestEditor editor, HttpMessageHandler handler, string service) =>
        new(editor.Host, editor.Main, Path.Combine(editor.Root, AssistantSettings.FileName), handler) { ServiceName = AiService.Find(service)!.Name };

    [AvaloniaTest]
    public async Task Connect_KeyAndNoModel_SuggestsOneAndRemembersIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var form = Form(editor, new Service { Models = """{"data":[{"id":"gpt-6-luna"},{"id":"gpt-6.2-sol"}]}""" }, AiService.OpenAiId);
        form.ApiKey = ApiKey;
        form.Model = null; // what the empty box says

        // Act
        await form.ConnectCommand.ExecuteAsync(null);

        // Assert
        var saved = AssistantSettings.Load(Path.Combine(editor.Root, AssistantSettings.FileName));
        Assert.That((saved.Source, saved.Model, saved.ApiKey), Is.EqualTo((AiService.OpenAiId, "gpt-6.2-sol", ApiKey)));
        Assert.That(form.IsChatting, Is.True, form.SetupProblem);
    }

    [AvaloniaTest]
    public async Task Connect_LocalServer_GetsNoKeyOfAnotherService()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service();
        var chat = Chat(editor, AiService.OpenAiId, service);
        chat.ServiceName = AiService.Find(AiService.LocalId)!.Name;

        // Act
        await chat.ConnectCommand.ExecuteAsync(null);

        // Assert
        Assert.That(service.Addresses, Is.EqualTo(new[] { $"{LocalServer}/v1/models" }));
        Assert.That(service.Keys, Has.All.Null);
    }

    [AvaloniaTest]
    public async Task Connect_WithoutAKey_AsksForItAndSendsNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var service = new Service();
        var form = Form(editor, service, "grok");

        // Act
        await form.ConnectCommand.ExecuteAsync(null);

        // Assert
        Assert.That(form.SetupProblem, Does.Contain("API key"));
        Assert.That(service.Addresses, Is.Empty);
    }

    [AvaloniaTest]
    public async Task ConnectButton_ServicePickedInTheForm_ConnectsWithTheSuggestedModel()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var form = new AssistantViewModel(editor.Host, editor.Main, Path.Combine(editor.Root, AssistantSettings.FileName), new Service());
        var window = new Window { Width = 400, Height = 900, Content = new AssistantView { DataContext = form } };
        window.Show();
        window.GetVisualDescendants().OfType<ComboBox>().First().SelectedItem = AiService.Find(AiService.LocalId)!.Name;
        Dispatcher.UIThread.RunJobs();
        var connect = window.GetVisualDescendants().OfType<Button>().Single(static button => button.Content as string == "Connect");

        // Act
        connect.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        await (form.ConnectCommand.ExecutionTask ?? Task.CompletedTask);

        // Assert
        Assert.That(form.IsChatting, Is.True, form.SetupProblem);
        Assert.That(form.ModelText, Is.EqualTo($"{ModelName} on localhost"));
        window.Close();
    }
}
