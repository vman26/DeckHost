using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.Core.Api;
using DeckHost.Core.Interfaces;

namespace DeckHost.App.Platform;

/// <summary>
/// Runs the local API while the user has it on, with the settings and apps from <c>api.json</c>. DeckHost settings →
/// Local API and AI changes them through <see cref="UpdateAsync"/>, which applies at once.
/// </summary>
public sealed class LocalApiService : IAsyncDisposable
{
    /// <summary>When each app last used the API, next to <c>api.json</c>.</summary>
    internal const string ActivityFileName = "api-activity.json";

    private static readonly TimeSpan ActivitySaveEvery = TimeSpan.FromMinutes(1);

    private readonly string _path;
    private readonly string _activityPath;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastUsed;
    private long _activitySavedAt;
    private readonly IDeviceHostService _host;
    private readonly LocalApi _api;
    private readonly SemaphoreSlim _changing = new(1, 1);
    private volatile LocalApiSettings _settings;
    private LocalApiServer? _server;

    public LocalApiService(IDeviceHostService host, IDeckEditor editor, string path, string version, ApiIcons? icons = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _path = path;
        _settings = LocalApiSettings.Load(path);
        _activityPath = Path.Combine(Path.GetDirectoryName(path)!, ActivityFileName);
        _lastUsed = new(LoadActivity(_activityPath));
        _api = new LocalApi(host, editor, () => _settings, version, icons);
        _api.Used += OnUsed;
    }

    public LocalApiSettings Settings => _settings;

    /// <summary>Where the settings are.</summary>
    public string Folder => Path.GetDirectoryName(_path)!;

    /// <summary>An app used the API (on any thread).</summary>
    public event Action? Used;

    /// <summary>The settings changed, or it started or stopped (on any thread).</summary>
    public event Action? Changed;

    /// <summary>When an app last used the API; null for never.</summary>
    public DateTimeOffset? LastUsed(string appId) => _lastUsed.TryGetValue(appId, out var at) ? at : null;

    private void OnUsed(string appId)
    {
        _lastUsed[appId] = DateTimeOffset.UtcNow;
        var saved = Interlocked.Read(ref _activitySavedAt);
        if ((saved == 0 || Environment.TickCount64 - saved > ActivitySaveEvery.TotalMilliseconds) &&
            Interlocked.CompareExchange(ref _activitySavedAt, Environment.TickCount64, saved) == saved)
        {
            SaveActivity();
        }

        Used?.Invoke();
    }

    private static Dictionary<string, DateTimeOffset> LoadActivity(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    private void SaveActivity()
    {
        try
        {
            var known = _settings;
            File.WriteAllText(_activityPath, JsonSerializer.Serialize(new Dictionary<string, DateTimeOffset>(_lastUsed.Where(pair => known.FindApp(pair.Key) is not null))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the "last used" times; they are saved again later.
        }
    }

    public bool IsRunning => _server is not null;

    /// <summary>Why it isn't running although it is on, or why the settings weren't saved.</summary>
    public string? Problem { get; private set; }

    /// <summary>Starts it when it is on.</summary>
    public Task StartAsync() => ApplyAsync(_settings, save: false);

    /// <summary>Saves and applies changed settings. Problems end up in <see cref="Problem"/>.</summary>
    public Task UpdateAsync(LocalApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ApplyAsync(settings, save: true);
    }

    private async Task ApplyAsync(LocalApiSettings settings, bool save)
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            Problem = null;
            var before = _settings;
            _settings = settings;
            if (save)
            {
                try
                {
                    settings.Save(_path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Problem = $"The settings couldn't be saved: {ex.Message}";
                }
            }

            var rebind = _server is not null && (settings.Port != before.Port || settings.WebhooksOnNetwork != before.WebhooksOnNetwork);
            if (_server is { } running && (!settings.Enabled || rebind))
            {
                _server = null;
                await running.DisposeAsync().ConfigureAwait(false);
            }

            if (settings.Enabled && _server is null)
            {
                try
                {
                    _server = new LocalApiServer(settings.Port, settings.WebhooksOnNetwork, _api.HandleAsync);
                    _host.AppendLog("Information", $"The local API listens on port {_server.Port}.");
                }
                catch (SocketException ex)
                {
                    Problem = ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                        ? $"Port {settings.Port} is used by another program. Choose another one."
                        : $"The local API couldn't start: {ex.Message}";
                    _host.AppendLog("Warning", Problem);
                }
            }
        }
        finally
        {
            _changing.Release();
        }

        Changed?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_lastUsed.IsEmpty)
            {
                SaveActivity();
            }

            if (_server is { } running)
            {
                _server = null;
                await running.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _changing.Release();
        }
    }
}
