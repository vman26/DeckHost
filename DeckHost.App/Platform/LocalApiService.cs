using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DeckHost.Core.Api;
using DeckHost.Core.Interfaces;

namespace DeckHost.App.Platform;

/// <summary>
/// Runs the local API while the user has it on, with the settings and keys from <c>api.json</c>. DeckHost settings →
/// Local API and AI changes them through <see cref="UpdateAsync"/>, which applies at once.
/// </summary>
public sealed class LocalApiService : IAsyncDisposable
{
    private readonly string _path;
    private readonly IDeviceHostService _host;
    private readonly LocalApi _api;
    private readonly SemaphoreSlim _changing = new(1, 1);
    private volatile LocalApiSettings _settings;
    private LocalApiServer? _server;

    public LocalApiService(IDeviceHostService host, IDeckEditor editor, string path, string version)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _path = path;
        _settings = LocalApiSettings.Load(path);
        _api = new LocalApi(host, editor, () => _settings, version);
    }

    public LocalApiSettings Settings => _settings;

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
            var complete = settings.Enabled ? settings.WithKeys() : settings;
            _settings = complete;
            if (save || complete != settings)
            {
                try
                {
                    complete.Save(_path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Problem = $"The settings couldn't be saved: {ex.Message}";
                }
            }

            var rebind = _server is not null && (complete.Port != before.Port || complete.WebhooksOnNetwork != before.WebhooksOnNetwork);
            if (_server is { } running && (!complete.Enabled || rebind))
            {
                _server = null;
                await running.DisposeAsync().ConfigureAwait(false);
            }

            if (complete.Enabled && _server is null)
            {
                try
                {
                    _server = new LocalApiServer(complete.Port, complete.WebhooksOnNetwork, _api.HandleAsync);
                    _host.AppendLog("Information", $"The local API listens on port {_server.Port}.");
                }
                catch (SocketException ex)
                {
                    Problem = ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                        ? $"Port {complete.Port} is used by another program. Choose another one."
                        : $"The local API couldn't start: {ex.Message}";
                    _host.AppendLog("Warning", Problem);
                }
            }
        }
        finally
        {
            _changing.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _changing.WaitAsync().ConfigureAwait(false);
        try
        {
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
