using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Assistant;
using DeckHost.App.Mcp;
using DeckHost.App.Platform;
using DeckHost.Core.Api;
using DeckHost.Core.Interfaces;
using ModelContextProtocol.Protocol;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The Ask DeckHost panel: a chat that sets up the deck. Everything runs on the UI thread except the requests; the
/// chat isn't kept after DeckHost closes.
/// </summary>
public sealed partial class AssistantViewModel : ViewModelBase, IAssistantUser
{
    private readonly MainViewModel _main;
    private readonly LocalApi _api;
    private readonly string _path;
    private readonly HttpMessageHandler? _handler;
    private readonly AiAppConnection? _apps;
    private AssistantSettings _settings;
    private DeckAssistant? _assistant;
    private DeckChangeLog? _changes;
    private CancellationTokenSource? _stop;
    private AssistantAnswerEntry? _answer;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private string _question = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyCanExecuteChangedFor(nameof(AskCommand), nameof(NewChatCommand), nameof(SetUpCommand))]
    private string? _activity;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChatting))]
    private bool _isSettingUp;

    // The setup form.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasService), nameof(HasAddress), nameof(TakesKey), nameof(HasKeyPage), nameof(KeyLabel), nameof(KeyHint), nameof(PicksModel), nameof(PicksClaudeModel), nameof(ServiceHint))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(FindModelsCommand))]
    private string? _serviceName;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _claudeModelName = ClaudeModel.All[0].Name;

    [ObservableProperty]
    private string _address = string.Empty;

    /// <summary>Picked from the list or typed; null or empty for a suggestion.</summary>
    [ObservableProperty]
    private string? _model;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSetupProblem))]
    private string? _setupProblem;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(FindModelsCommand), nameof(OpenAppCommand))]
    private bool _isConnecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenAppText), nameof(GetAppText), nameof(HasApp))]
    [NotifyCanExecuteChangedFor(nameof(OpenAppCommand))]
    private string? _appTitle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAppStatus))]
    private string? _appStatus;

    public AssistantViewModel(IDeviceHostService host, MainViewModel main, LocalApiService api)
        : this(host, main, AssistantSettings.DefaultPath, apps: new AiAppConnection(api, new AiApps()))
    {
    }

    /// <param name="handler">Tests answer the requests here; null for the network.</param>
    internal AssistantViewModel(IDeviceHostService host, MainViewModel main, string path, HttpMessageHandler? handler = null, AiAppConnection? apps = null)
    {
        _apps = apps;
        _main = main;
        _path = path;
        _handler = handler;
        _settings = AssistantSettings.Load(path);
        _api = new LocalApi(host, main.EditorFor(() => _changes), static () => new LocalApiSettings(), AppInfo.Version);
        _isSettingUp = !_settings.IsReady;
        FillForm();
    }

    /// <summary>The chat, oldest first.</summary>
    public ObservableCollection<AssistantEntry> Entries { get; } = [];

    public bool IsEmpty => Entries.Count == 0;

    public bool IsWorking => Activity is not null;

    public bool IsChatting => !IsSettingUp;

    public bool HasSetupProblem => SetupProblem is not null;

    /// <summary>The service picked in the form.</summary>
    private AiService? Picked => AiService.All.FirstOrDefault(service => service.Name == ServiceName);

    public IReadOnlyList<string> Services { get; } = [.. AiService.All.Select(static service => service.Name)];

    public bool HasService => Picked is not null;

    public bool HasAddress => Picked is { HasAddress: true };

    public bool TakesKey => Picked is { Key: not AiKey.None };

    public bool HasKeyPage => KeyPage is not null;

    /// <summary>Where the user makes a key for the picked service.</summary>
    public string? KeyPage => Picked?.KeyPage;

    public string KeyLabel => Picked is { Key: AiKey.Optional } ? "API key (if it needs one)" : "API key";

    /// <summary>Whether a key is stored: the form says so instead of showing it.</summary>
    public string KeyHint => _settings.KeyOf(Picked?.Id) is null ? "Paste your key" : "Saved. Type a new one to replace it.";

    public bool PicksClaudeModel => Picked is { Protocol: AiProtocol.Claude };

    public bool PicksModel => Picked is { Protocol: not AiProtocol.Claude };

    public IReadOnlyList<string> ClaudeModels { get; } = [.. ClaudeModel.All.Select(static model => model.Name)];

    public ObservableCollection<string> FoundModels { get; } = [];

    public string ServiceHint => Picked switch
    {
        null => string.Empty,
        { IsLocal: true } => "Free and private: questions go only to the server you fill in here. You need Ollama (http://localhost:11434), LM Studio (http://localhost:1234), llama.cpp or another server like them, with a model that can use tools and a context length of at least 16,000 tokens. Small models make more mistakes and can be slow.",
        { HasAddress: true } => "For any service or company server with the OpenAI Chat Completions API and tools. Fill in its base address, such as https://example.com/v1. " + SentText("that server", pictures: false),
        { } service => $"You pay {service.Company} for what you use, apart from any free use it offers. " + SentText(service.Company, service.SeesPictures),
    };

    private static string SentText(string company, bool pictures) => $"Your questions go to {company}, with what the AI reads about your deck: names, texts, settings{(pictures ? ", variables and key pictures" : " and variables")}. Passwords and other secret settings stay here.";

    public bool CanForget => _settings.Source is not null;

    /// <summary>Which model answers, under the question box.</summary>
    public string ModelText => _settings.Service switch
    {
        null => string.Empty,
        { Protocol: AiProtocol.Claude } => ClaudeModel.All.FirstOrDefault(model => model.Id == _settings.Model)?.Name.Split(" (")[0] ?? _settings.Model,
        { HasAddress: true } => $"{_settings.Model} on {new Uri(_settings.Address).Host}",
        { } service => $"{_settings.Model}, {service.Company}",
    };

    // The apps that work with a plan.
    private AiApp? PickedApp => AiApp.All.FirstOrDefault(app => app.Title == AppTitle);

    public IReadOnlyList<string> AppTitles { get; } = [.. AiApp.All.Select(static app => app.Title)];

    public bool HasApp => PickedApp is not null;

    public string OpenAppText => PickedApp is { } app ? $"Open {app.Name}" : "Open";

    public string GetAppText => $"Get {PickedApp?.Name}";

    /// <summary>Where the user gets the picked app.</summary>
    public string? AppPage => PickedApp?.InstallPage;

    /// <summary>Questions to start with.</summary>
    public IReadOnlyList<string> Examples { get; } =
    [
        "What does each key do?",
        "Put media controls on the empty keys",
        "Make a page with a clock, a timer and a counter",
    ];

    [RelayCommand]
    private Task AskExampleAsync(string example)
    {
        Question = example;
        return AskAsync();
    }

    private bool CanAsk => !IsWorking && !string.IsNullOrWhiteSpace(Question);

    [RelayCommand(CanExecute = nameof(CanAsk))]
    private async Task AskAsync()
    {
        if (!CanAsk || !_settings.IsReady)
        {
            return;
        }

        var question = Question.Trim();
        Question = string.Empty;
        Add(new AssistantAskedEntry(question));
        var changes = _changes = new DeckChangeLog();
        using var stop = _stop = new CancellationTokenSource();
        Activity = "Thinking…";
        try
        {
            _assistant ??= Create();
            await _assistant.AskAsync(question, _main.DescribeView(), this, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Add(new AssistantProblemEntry("Stopped."));
        }
        catch (AssistantException ex)
        {
            Add(new AssistantProblemEntry(ex.Message));
        }
        finally
        {
            EndText();
            _stop = null;
            _changes = null;
            Activity = null;
            if (!changes.IsEmpty)
            {
                Add(new AssistantUndoEntry(_main, changes));
            }
        }
    }

    private DeckAssistant Create()
    {
        var deck = new InProcessDeckApi(_api);
        return new DeckAssistant(_settings, deck, new AssistantGate(deck, _main.ControlName), _handler);
    }

    /// <summary>Stops after the step it is doing; what it changed so far stays, with its Undo.</summary>
    [RelayCommand]
    private void Stop() => _stop?.Cancel();

    private bool CanChange => !IsWorking;

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void NewChat()
    {
        ForgetChat();
        Entries.Clear();
        OnPropertyChanged(nameof(IsEmpty));
    }

    private void ForgetChat()
    {
        _assistant?.Dispose();
        _assistant = null;
    }

    private void Add(AssistantEntry entry)
    {
        EndText();
        Entries.Add(entry);
        OnPropertyChanged(nameof(IsEmpty));
    }

    // ---------------------------------------------------------------- what the assistant shows

    void IAssistantUser.Write(string text)
    {
        if (_answer is null)
        {
            var answer = new AssistantAnswerEntry();
            Add(answer);
            _answer = answer;
        }

        Activity = "Writing…";
        _answer.Append(text);
    }

    void IAssistantUser.EndText() => EndText();

    private void EndText()
    {
        _answer?.Finish();
        _answer = null;
    }

    void IAssistantUser.Working(DeckTool tool) => Activity = tool.ReadOnly ? "Looking at your deck…" : "Changing your deck…";

    void IAssistantUser.Worked(DeckTool tool, IReadOnlyDictionary<string, JsonElement> input, CallToolResult result)
    {
        Activity = "Thinking…";
        if (!tool.ReadOnly && result.IsError != true)
        {
            Add(new AssistantStepEntry(Describe(tool, input, result)));
        }
    }

    async Task<bool> IAssistantUser.AllowAsync(AssistantQuestion question, CancellationToken cancellation)
    {
        var entry = new AssistantQuestionEntry(question);
        Add(entry);
        Activity = "Waiting for you…";
        using var registration = cancellation.Register(entry.Close);
        return await entry.Answer;
    }

    private string Describe(DeckTool tool, IReadOnlyDictionary<string, JsonElement> input, CallToolResult result)
    {
        string Given(string name) => input.TryGetValue(name, out var value) ? ApiTextConverter.TextOf(value) : string.Empty;
        T? Answer<T>() where T : class => result.Content.FirstOrDefault() is TextContentBlock { Text: var text } ? JsonSerializer.Deserialize<T>(text, JsonSerializerOptions.Web) : null;

        return tool.Name switch
        {
            "set_control" => $"{_main.ControlName(Given("layout"), Given("control"))}: {(Answer<ApiChangeResult>()?.Control is { } now ? now.Text is { Length: > 0 } text ? $"{now.ActionName} \"{text}\"" : now.ActionName : "changed")}",
            "clear_control" => $"{_main.ControlName(Given("layout"), Given("control"))}: cleared",
            "create_profile" => $"New profile: {Answer<ApiLayout>()?.Name}",
            "add_page" => $"New page: {Answer<ApiLayout>()?.Name}",
            "press_control" => $"Used {Given("control")}",
            "set_variable" => $"Set {Given("name")} to {Given("value")}",
            _ => tool.Title,
        };
    }

    // ---------------------------------------------------------------- the connection

    private void FillForm()
    {
        ServiceName = _settings.Service?.Name;
        FillService();
        OnPropertyChanged(nameof(CanForget));
        OnPropertyChanged(nameof(ModelText));
    }

    partial void OnServiceNameChanged(string? value) => FillService();

    /// <summary>Shows what is known of the picked service.</summary>
    private void FillService()
    {
        var known = _settings.ConnectionOf(Picked?.Id);
        ApiKey = string.Empty;
        ClaudeModelName = (ClaudeModel.All.FirstOrDefault(model => model.Id == known.Model) ?? ClaudeModel.All[0]).Name;
        Address = known.Address ?? Picked?.Address ?? string.Empty;
        FoundModels.Clear();
        if (known.Model is { } model)
        {
            FoundModels.Add(model);
        }

        Model = known.Model;
        SetupProblem = null;
        OnPropertyChanged(nameof(KeyHint));
    }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private void SetUp()
    {
        FillForm();
        IsSettingUp = true;
    }

    [RelayCommand]
    private void CancelSetUp()
    {
        if (_settings.IsReady)
        {
            IsSettingUp = false;
        }
    }

    private bool CanConnect => !IsConnecting && HasService;

    public bool HasAppStatus => AppStatus is not null;

    private bool CanOpenApp => !IsConnecting && HasApp;

    partial void OnAppTitleChanged(string? value) => AppStatus = null;

    /// <summary>For users with a plan: opens the plan's own app, connected to DeckHost.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenApp))]
    private async Task OpenAppAsync()
    {
        if (_apps is null || PickedApp is not { } app)
        {
            return;
        }

        IsConnecting = true;
        AppStatus = $"Connecting {app.Name} to DeckHost…";
        try
        {
            await _apps.OpenAsync(app);
            AppStatus = $"{app.Name} opens in a terminal. Ask there; your deck changes here.";
        }
        catch (AssistantException ex)
        {
            AppStatus = ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    /// <summary>What the form says, with the readable name of a Claude model as its id.</summary>
    private AssistantSettings Wanted() => _settings.With(
        Picked!.Id,
        ApiKey,
        PicksClaudeModel ? ClaudeModel.All.First(model => model.Name == ClaudeModelName).Id : Model?.Trim() is { Length: > 0 } model ? model : null,
        HasAddress ? Address.Trim() : null);

    /// <summary>What is still missing, before anything is sent.</summary>
    private static string? Missing(AssistantSettings wanted) => wanted switch
    {
        { Service.HasAddress: true } when !AssistantSettings.IsAddress(wanted.Address) => "Fill in the whole address, such as http://localhost:11434 for Ollama.",
        { HasAccess: false } => "Paste your API key first.",
        _ => null,
    };

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task FindModelsAsync() => WhileConnecting(async () =>
    {
        var wanted = Wanted();
        SetupProblem = Missing(wanted);
        if (!HasSetupProblem)
        {
            await FindModelsAsync(wanted);
        }
    });

    /// <summary>Lists the service's models, which also shows that the key works, and suggests one when none was picked.</summary>
    private async Task<IReadOnlyList<string>> FindModelsAsync(AssistantSettings wanted)
    {
        using var http = new AiHttp(wanted, _handler);
        var found = await http.ListModelsAsync(CancellationToken.None);
        var picked = Model?.Trim();
        FoundModels.Clear();
        foreach (var model in found)
        {
            FoundModels.Add(model);
        }

        Model = picked is { Length: > 0 } ? picked : wanted.Service!.Suggest(found)!;
        return found;
    }

    /// <summary>Checks the connection and keeps it. Another connection starts a new conversation.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync() => WhileConnecting(async () =>
    {
        var wanted = Wanted();
        SetupProblem = Missing(wanted) ?? await CheckAsync(wanted);
        if (HasSetupProblem)
        {
            return;
        }

        wanted = Wanted();
        wanted.Save(_path);
        _settings = wanted;
        NewChat();
        FillForm();
        IsSettingUp = false;
    });

    private async Task<string?> CheckAsync(AssistantSettings wanted)
    {
        if (PicksClaudeModel)
        {
            return await ClaudeConversation.CheckAsync(wanted, _handler, CancellationToken.None);
        }

        IReadOnlyList<string> found;
        try
        {
            found = await FindModelsAsync(wanted);
        }
        catch (AssistantException) when (wanted.Service!.Id == AiService.OtherId && wanted.IsReady)
        {
            // Not every server lists its models; the first question shows whether it works.
            return null;
        }

        return found.Contains(Model!) || !wanted.Service!.IsLocal ? null : $"The server doesn't have {Model}. Pick one from the list.";
    }

    /// <summary>Runs a step of the form and shows what goes wrong.</summary>
    private async Task WhileConnecting(Func<Task> work)
    {
        IsConnecting = true;
        SetupProblem = null;
        try
        {
            await work();
        }
        catch (AssistantException ex)
        {
            SetupProblem = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetupProblem = $"The connection couldn't be saved: {ex.Message}";
        }
        finally
        {
            IsConnecting = false;
        }
    }

    /// <summary>Takes the keys and connections off this computer.</summary>
    [RelayCommand]
    private void Forget()
    {
        try
        {
            File.Delete(_path);
            _settings = new AssistantSettings();
            NewChat();
            FillForm();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetupProblem = $"The connection couldn't be removed: {ex.Message}";
        }
    }
}

/// <summary>One thing in the chat.</summary>
public abstract class AssistantEntry : ObservableObject;

/// <summary>What the user asked.</summary>
public sealed class AssistantAskedEntry(string text) : AssistantEntry
{
    public string Text { get; } = text;
}

/// <summary>Text of the assistant. It shows plainly while it comes in and with its formatting once it is complete.</summary>
public sealed partial class AssistantAnswerEntry : AssistantEntry
{
    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Markdown))]
    private bool _isComplete;

    public string Markdown => IsComplete ? Text : string.Empty;

    internal void Append(string text) => Text = (Text + text).TrimStart();

    internal void Finish() => IsComplete = true;
}

/// <summary>Something it did.</summary>
public sealed class AssistantStepEntry(string text) : AssistantEntry
{
    public string Text { get; } = text;
}

/// <summary>Why it stopped.</summary>
public sealed class AssistantProblemEntry(string text) : AssistantEntry
{
    public string Text { get; } = text;
}

/// <summary>A yes or no the assistant waits for.</summary>
public sealed partial class AssistantQuestionEntry : AssistantEntry
{
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    private string? _outcome;

    internal AssistantQuestionEntry(AssistantQuestion question)
    {
        Text = question.Text;
        Details = question.Details;
    }

    public string Text { get; }

    public string Details { get; }

    public bool HasDetails => Details.Length > 0;

    public bool IsOpen => Outcome is null;

    internal Task<bool> Answer => _answer.Task;

    [RelayCommand]
    private void Allow() => End(true, "You said yes.");

    [RelayCommand]
    private void Refuse() => End(false, "You said no.");

    internal void Close() => End(false, "Not answered.");

    private void End(bool allowed, string outcome)
    {
        if (_answer.TrySetResult(allowed))
        {
            Outcome = outcome;
        }
    }
}

/// <summary>Takes back what one answer changed.</summary>
public sealed partial class AssistantUndoEntry : AssistantEntry
{
    private readonly MainViewModel _main;
    private readonly DeckChangeLog _changes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoCommand))]
    private string _text;

    private bool _isUndone;

    internal AssistantUndoEntry(MainViewModel main, DeckChangeLog changes)
    {
        _main = main;
        _changes = changes;
        var controls = changes.Changes.Select(static change => (change.LayoutId, change.ControlId)).Distinct().Count();
        _text = string.Join(" and ", new[] { Count(controls, "control changed", "controls changed"), Count(changes.Layouts.Count, "page or profile added", "pages or profiles added") }.Where(static part => part.Length > 0));
    }

    private bool CanUndo => !_isUndone;

    private static string Count(int number, string one, string more) => number == 0 ? string.Empty : $"{number} {(number == 1 ? one : more)}";

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        _isUndone = true;
        var left = _main.TakeBack(_changes);
        Text = left == 0 ? "Undone" : $"Undone, except {Count(left, "thing", "things")} you changed since";
    }
}
