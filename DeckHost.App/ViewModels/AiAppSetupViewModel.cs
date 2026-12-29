using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Assistant;
using DeckHost.App.Platform;

namespace DeckHost.App.ViewModels;

/// <summary>
/// Connecting an AI app: the user picks it, DeckHost does its part, shows what is left to do, and says when the app has
/// connected. In the Ask DeckHost panel and in DeckHost settings → Local API and AI.
/// </summary>
public sealed partial class AiAppSetupViewModel : ViewModelBase
{
    private readonly AiAppConnection _connection;

    /// <summary>The app being set up, and since when: it is connected once it uses DeckHost after that.</summary>
    private (string AppId, DateTimeOffset Since)? _waitingFor;

    [ObservableProperty]
    private string? _appTitle;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectText), nameof(CanSetUpAgain))]
    private bool _isConnected;

    /// <summary>Whether <see cref="Status"/> says that it works.</summary>
    [ObservableProperty]
    private bool _isDone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSteps))]
    private IReadOnlyList<SetupStep> _steps = [];

    [ObservableProperty]
    private bool _isWaiting;

    internal AiAppSetupViewModel(AiAppConnection connection)
    {
        _connection = connection;
        connection.Api.Used += OnUsed;
    }

    /// <summary>The view puts this on the clipboard.</summary>
    public event Action<string>? CopyRequested;

    private AiApp? Picked => AiApp.All.FirstOrDefault(app => app.Title == AppTitle);

    public IReadOnlyList<string> AppTitles { get; } = [.. AiApp.All.Where(static app => app.WorksHere).Select(static app => app.Title)];

    public bool HasApp => Picked is not null;

    public string ConnectText => Picked switch
    {
        null => string.Empty,
        { IsByHand: true } => T("Show me how"),
        { CanOpen: true } app when IsConnected => T($"Open {app.Name}"),
        { } app => T($"Connect {app.Name}"),
    };

    /// <summary>For an app that opens at once when it has connected before: the user may have removed DeckHost there.</summary>
    public bool CanSetUpAgain => IsConnected && Picked is { DesktopScheme: not null };

    /// <summary>Where the user gets the picked app.</summary>
    public string? AppPage => Picked?.InstallPage is { Length: > 0 } page ? page : null;

    public bool HasAppPage => AppPage is not null;

    public string GetAppText => T($"Get {Picked?.Name ?? string.Empty}");

    public bool HasStatus => Status is not null;

    public bool HasSteps => Steps.Count > 0;

    partial void OnAppTitleChanged(string? value)
    {
        _waitingFor = null;
        (IsWaiting, IsDone, Status, Steps) = (false, false, null, []);
        IsConnected = Picked is { } app && _connection.HasConnected(app);
        OnPropertyChanged(string.Empty);
        ConnectCommand.NotifyCanExecuteChanged();
    }

    private bool CanConnect => !IsBusy && HasApp;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task ConnectAsync() => ConnectAsync(again: false);

    [RelayCommand]
    private Task SetUpAgainAsync() => ConnectAsync(again: true);

    private async Task ConnectAsync(bool again)
    {
        if (IsBusy || Picked is not { } app)
        {
            return;
        }

        IsBusy = true;
        (IsWaiting, IsDone, Steps, Status) = (false, false, [], T($"Connecting {app.Name}…"));
        var since = DateTimeOffset.UtcNow;
        try
        {
            var setup = await _connection.ConnectAsync(app, again);
            if (app != Picked)
            {
                return;
            }

            if (setup.ToClipboard is { } text)
            {
                CopyRequested?.Invoke(text);
            }

            (Status, Steps) = (setup.Status, setup.Steps);
            if (setup.Steps.Count > 0)
            {
                _waitingFor = (setup.AppId, since);
                IsWaiting = true;
                CheckConnected();
            }
        }
        catch (AssistantException ex)
        {
            Status = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Copy(string text) => CopyRequested?.Invoke(text);

    private void OnUsed() => Dispatcher.UIThread.Post(CheckConnected);

    /// <summary>The app started DeckHost: the setup worked.</summary>
    private void CheckConnected()
    {
        if (_waitingFor is not { } wanted || Picked is not { } app || !(_connection.Api.LastUsed(wanted.AppId) >= wanted.Since))
        {
            return;
        }

        _waitingFor = null;
        IsWaiting = false;
        IsConnected = true;
        IsDone = true;
        Status = app.IsByHand
            ? T("It works: the app has connected to DeckHost. Ask there from now on; your deck changes here.")
            : T($"It works: {app.Name} has connected to DeckHost. Ask there from now on; your deck changes here.");

        // The question is still useful, the steps before it are done.
        Steps = [new SetupStep(0, T("For example, ask:"), AiAppConnection.FirstQuestion, T("Copy the question"), ShowsCopy: true)];
    }

    /// <summary>The page with this closed.</summary>
    public void Detach() => _connection.Api.Used -= OnUsed;
}
