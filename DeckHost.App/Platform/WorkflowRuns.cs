using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DeckHost.Core.Interfaces;
using DeckHost.Core.Models;

namespace DeckHost.App.Platform;

/// <summary>When each workflow last started, for the Automations page; kept in <c>workflow-runs.json</c> between runs of DeckHost.</summary>
public sealed class WorkflowRuns : IDisposable
{
    /// <summary>A workflow on a timer starts all day, so the file is written now and then, and when DeckHost closes.</summary>
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(10);

    /// <summary>Workflows that are gone stay in the file until newer ones push them out.</summary>
    private const int Kept = 500;

    private readonly IDeviceHostService _host;
    private readonly string _path;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _last;
    private long _savedAt = Environment.TickCount64;
    private volatile bool _changed;

    public WorkflowRuns(IDeviceHostService host, string path)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _path = path;
        _last = new(Load(path));
        host.WorkflowTraced += OnTraced;
    }

    /// <summary>A workflow started (on any thread).</summary>
    public event Action? Started;

    public DateTimeOffset? LastRun(string layoutId, string controlId) => _last.TryGetValue(KeyOf(layoutId, controlId), out var at) ? at : null;

    private static string KeyOf(string layoutId, string controlId) => $"{layoutId}|{controlId}".ToLowerInvariant();

    private void OnTraced(WorkflowTrace trace)
    {
        if (trace.Kind != WorkflowTraceKind.Started)
        {
            return;
        }

        _last[KeyOf(trace.ProfileId, trace.ControlId)] = trace.Time;
        _changed = true;
        var saved = Interlocked.Read(ref _savedAt);
        if (Environment.TickCount64 - saved > SaveEvery.TotalMilliseconds && Interlocked.CompareExchange(ref _savedAt, Environment.TickCount64, saved) == saved)
        {
            Save();
        }

        Started?.Invoke();
    }

    private static Dictionary<string, DateTimeOffset> Load(string path)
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

    private void Save()
    {
        if (!_changed)
        {
            return;
        }

        _changed = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Dictionary<string, DateTimeOffset>(_last.OrderByDescending(static pair => pair.Value).Take(Kept))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the "last run" times; they are saved again later.
        }
    }

    public void Dispose()
    {
        _host.WorkflowTraced -= OnTraced;
        Save();
    }
}
