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
    private readonly ClaudeCodeConnection? _claudeCode;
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
    [NotifyPropertyChangedFor(nameof(UsesLocal))]
    private bool _usesClaude = true;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _claudeModelName = ClaudeModel.All[0].Name;

    [ObservableProperty]
    private string _localAddress = AssistantSettings.DefaultLocalAddress;

    [ObservableProperty]
    private string? _localModel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSetupProblem))]
    private string? _setupProblem;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand), nameof(FindModelsCommand), nameof(OpenInClaudeCommand))]
    private bool _isConnecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClaudeCodeStatus))]
    private string? _claudeCodeStatus;

    public AssistantViewModel(IDeviceHostService host, MainViewModel main, LocalApiService api)
        : this(host, main, AssistantSettings.DefaultPath, claudeCode: new ClaudeCodeConnection(api, new ClaudeCode()))
    {
    }

    /// <param name="handler">Tests answer the requests here; null for the network.</param>
    internal AssistantViewModel(IDeviceHostService host, MainViewModel main, string path, HttpMessageHandler? handler = null, ClaudeCodeConnection? claudeCode = null)
    {
        _claudeCode = claudeCode;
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

    public bool UsesLocal
    {
        get => !UsesClaude;
        set => UsesClaude = !value;
    }

    public bool HasSetupProblem => SetupProblem is not null;

    public IReadOnlyList<string> ClaudeModels { get; } = [.. ClaudeModel.All.Select(static model => model.Name)];

    public ObservableCollection<string> FoundModels { get; } = [];

    /// <summary>Whether a key is stored: the form says so instead of showing it.</summary>
    public string KeyHint => _settings.ApiKey is null ? "sk-ant-…" : "Saved. Type a new one to replace it.";

    public bool CanForget => _settings.Source is not null;

    /// <summary>Which model answers, under the question box.</summary>
    public string ModelText => _settings.Source == AssistantSource.Local
        ? $"{_settings.LocalModel} on {new Uri(_settings.LocalAddress).Host}"
        : ClaudeModel.All.FirstOrDefault(model => model.Id == _settings.ClaudeModel)?.Name.Split(" (")[0] ?? _settings.ClaudeModel;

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
        UsesClaude = _settings.Source != AssistantSource.Local;
        ApiKey = string.Empty;
        ClaudeModelName = (ClaudeModel.All.FirstOrDefault(model => model.Id == _settings.ClaudeModel) ?? ClaudeModel.All[0]).Name;
        LocalAddress = _settings.LocalAddress;
        FoundModels.Clear();
        if (_settings.LocalModel is { } known)
        {
            FoundModels.Add(known);
        }

        LocalModel = _settings.LocalModel;
        SetupProblem = null;
        OnPropertyChanged(nameof(KeyHint));
        OnPropertyChanged(nameof(CanForget));
        OnPropertyChanged(nameof(ModelText));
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

    private bool CanConnect => !IsConnecting;

    public bool HasClaudeCodeStatus => ClaudeCodeStatus is not null;

    /// <summary>For users with a Claude plan: opens their own Claude Code, connected to DeckHost.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task OpenInClaudeAsync()
    {
        if (_claudeCode is null)
        {
            return;
        }

        IsConnecting = true;
        ClaudeCodeStatus = "Connecting Claude Code to DeckHost…";
        try
        {
            await _claudeCode.OpenAsync();
            ClaudeCodeStatus = "Claude Code opens in a terminal. Ask there; your deck changes here.";
        }
        catch (AssistantException ex)
        {
            ClaudeCodeStatus = ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task FindModelsAsync()
    {
        IsConnecting = true;
        SetupProblem = null;
        try
        {
            var found = await LocalModels.ListAsync(LocalAddress.Trim(), _handler);
            var picked = LocalModel;
            FoundModels.Clear();
            foreach (var model in found)
            {
                FoundModels.Add(model);
            }

            LocalModel = picked is not null && found.Contains(picked) ? picked : found[0];
        }
        catch (AssistantException ex)
        {
            SetupProblem = ex.Message;
        }
        finally
        {
            IsConnecting = false;
        }
    }

    /// <summary>Checks the connection and keeps it. Another connection starts a new conversation.</summary>
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        if (UsesLocal && string.IsNullOrEmpty(LocalModel))
        {
            await FindModelsAsync();
            if (HasSetupProblem)
            {
                return;
            }
        }

        var wanted = _settings with
        {
            Source = UsesClaude ? AssistantSource.Claude : AssistantSource.Local,
            ClaudeModel = ClaudeModel.All.First(model => model.Name == ClaudeModelName).Id,
            LocalAddress = LocalAddress.Trim(),
            LocalModel = LocalModel,
        };
        if (UsesClaude && ApiKey.Trim().Length > 0)
        {
            wanted = wanted.WithApiKey(ApiKey);
        }

        if (!wanted.IsReady)
        {
            SetupProblem = UsesClaude ? "Paste your API key first." : "Pick a model first.";
            return;
        }

        IsConnecting = true;
        SetupProblem = null;
        try
        {
            SetupProblem = UsesClaude ? await DeckAssistant.CheckAsync(wanted, _handler) : await CheckLocalAsync(wanted);
            if (HasSetupProblem)
            {
                return;
            }

            wanted.Save(_path);
            _settings = wanted;
            NewChat();
            FillForm();
            IsSettingUp = false;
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

    private async Task<string?> CheckLocalAsync(AssistantSettings wanted)
    {
        try
        {
            return (await LocalModels.ListAsync(wanted.LocalAddress, _handler)).Contains(wanted.LocalModel!) ? null : $"The server doesn't have {wanted.LocalModel}. Click Find models and pick one.";
        }
        catch (AssistantException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Takes the key and the connection off this computer.</summary>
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
