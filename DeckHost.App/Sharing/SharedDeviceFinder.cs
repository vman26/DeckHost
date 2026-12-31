using DeckHost.Device.Hid;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DeckHost.App.Sharing;

/// <summary>A plugged-in USB device DeckHost wasn't taught, with the shared devices it can be (the likeliest first).</summary>
public sealed record RecognizedDevice(HidDeviceInfo Hardware, IReadOnlyList<SharedDevice> Matches);

/// <summary>What the user chose about recognizing devices.</summary>
/// <param name="IsOn">Whether to look at all.</param>
/// <param name="Refused">Ids of the shared devices they said no to.</param>
public sealed record SharedDeviceChoices(bool IsOn, IReadOnlyCollection<string> Refused);

/// <summary>
/// Recognizes USB devices other people taught DeckHost: at the start and when something is plugged in, it looks the devices that
/// aren't described yet up in the shared list. The list is read again after <see cref="ListAge"/>, only when it is needed.
/// </summary>
public sealed class SharedDeviceFinder : IDisposable
{
    /// <summary>Plugging one device in is announced several times.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan ListAge = TimeSpan.FromHours(12);

    private readonly IHidDeviceSource _source;
    private readonly IHidDescriptionStore _store;
    private readonly Func<CancellationToken, Task<IReadOnlyList<SharedDevice>>> _load;
    private readonly Func<SharedDeviceChoices> _read;
    private readonly Action<SharedDeviceChoices> _write;
    private readonly Action<string>? _log;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _looking = new(1, 1);
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly ITimer _settled;
    private IReadOnlyList<SharedDevice>? _list;
    private DateTimeOffset _listRead;
    private IReadOnlyList<RecognizedDevice> _found = [];
    private bool _started;

    public SharedDeviceFinder(
        IHidDeviceSource source,
        IHidDescriptionStore store,
        Func<CancellationToken, Task<IReadOnlyList<SharedDevice>>> load,
        Func<SharedDeviceChoices> read,
        Action<SharedDeviceChoices> write,
        Action<string>? log = null,
        TimeProvider? time = null)
    {
        (_source, _store, _load, _read, _write, _log) = (source, store, load, read, write, log);
        _time = time ?? TimeProvider.System;
        _settled = _time.CreateTimer(_ => _ = LookAsync(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary><see cref="Found"/> changed (on a background thread).</summary>
    public event Action? Changed;

    /// <summary>The recognized devices the user hasn't answered about yet.</summary>
    public IReadOnlyList<RecognizedDevice> Found => Volatile.Read(ref _found);

    public bool IsOn
    {
        get => _read().IsOn;
        set
        {
            _write(_read() with { IsOn = value });
            _ = LookAsync();
        }
    }

    /// <summary>Follows what is plugged in from now on.</summary>
    public void Start()
    {
        if (!_started)
        {
            _started = true;
            _source.Changed += OnPlugged;
            _ = LookAsync();
        }
    }

    private void OnPlugged(object? sender, EventArgs e)
    {
        try
        {
            _settled.Change(Settle, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>Looks again: something was plugged in, saved or refused.</summary>
    public Task LookAsync() => Task.Run(async () =>
    {
        try
        {
            await _looking.WaitAsync(_stop.Token).ConfigureAwait(false);
            try
            {
                Show(await FindAsync().ConfigureAwait(false));
            }
            finally
            {
                _looking.Release();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // Closing, or the list took too long: the next device that is plugged in asks again.
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SharedDeviceException)
        {
            _log?.Invoke($"The list of shared USB devices couldn't be read: {ex.Message}");
        }
    });

    private async Task<IReadOnlyList<RecognizedDevice>> FindAsync()
    {
        var choices = _read();
        if (!choices.IsOn)
        {
            return [];
        }

        var descriptions = _store.Descriptions;
        var unknown = _source.List().Where(hardware => CanBeRead(hardware)
            && !descriptions.Any(description => description.IsFor(hardware.VendorId, hardware.ProductId, hardware.UsagePage, hardware.Usage))).ToList();
        if (unknown.Count == 0)
        {
            return [];
        }

        var list = await ListAsync().ConfigureAwait(false);
        // One device can have several interfaces that fit when the shared one doesn't say which.
        return [.. unknown
            .Select(hardware => new RecognizedDevice(hardware, [.. MatchesOf(hardware, list).Where(device => !choices.Refused.Contains(device.Id))]))
            .Where(static found => found.Matches.Count > 0)
            .DistinctBy(static found => (found.Hardware.VendorId, found.Hardware.ProductId))];
    }

    private static bool CanBeRead(HidDeviceInfo hardware) => !hardware.IsKnownDeck && !(OperatingSystem.IsWindows() && hardware.IsReservedOnWindows);

    private void Show(IReadOnlyList<RecognizedDevice> found)
    {
        static IEnumerable<string> Key(IReadOnlyList<RecognizedDevice> devices) =>
            devices.Select(static device => $"{device.Hardware.Path}|{string.Join('|', device.Matches.Select(static match => match.ToCode()))}");

        if (!Key(found).SequenceEqual(Key(_found), StringComparer.Ordinal))
        {
            Volatile.Write(ref _found, found);
            Changed?.Invoke();
        }
    }

    /// <summary>The shared devices this one can be: cheap pads share their USB ids, so what it calls itself goes first.</summary>
    public static IReadOnlyList<SharedDevice> MatchesOf(HidDeviceInfo hardware, IReadOnlyList<SharedDevice> list) =>
        [.. list.Where(device => device.IsFor(hardware))
            .OrderByDescending(device => string.Equals(device.UsbName, hardware.Name, StringComparison.OrdinalIgnoreCase))
            .ThenBy(static device => device.FullName, StringComparer.OrdinalIgnoreCase)];

    /// <summary>The shared list; the one from before when it can't be read now.</summary>
    public async Task<IReadOnlyList<SharedDevice>> ListAsync()
    {
        await _loading.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            if (_list is null || _time.GetUtcNow() - _listRead > ListAge)
            {
                try
                {
                    _list = await _load(_stop.Token).ConfigureAwait(false);
                    _listRead = _time.GetUtcNow();
                }
                catch (Exception ex) when (_list is not null && ex is HttpRequestException or IOException or SharedDeviceException)
                {
                    _log?.Invoke($"The list of shared USB devices couldn't be read again: {ex.Message}");
                }
            }

            return _list ?? [];
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>The user doesn't want this device: it isn't offered again (it stays in the device creator).</summary>
    public Task RefuseAsync(RecognizedDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var choices = _read();
        _write(choices with { Refused = [.. choices.Refused.Union(device.Matches.Select(static match => match.Id), StringComparer.Ordinal)] });
        return LookAsync();
    }

    public void Dispose()
    {
        _source.Changed -= OnPlugged;
        _stop.Cancel();
        _settled.Dispose();
    }
}
