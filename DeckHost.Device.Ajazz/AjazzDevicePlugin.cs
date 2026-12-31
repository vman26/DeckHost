using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;

namespace DeckHost.Device.Ajazz;

/// <summary>
/// Ajazz decks, and the same decks sold under other brands, over USB HID (no vendor app and no
/// OpenAction plugin needed; close those, since two programs drawing on one deck disturb each
/// other). Decks are followed as they are plugged in and out; one seen before stays listed while
/// unplugged, so its profiles can be edited.
/// </summary>
public sealed class AjazzDevicePlugin : IDevicePlugin, IDeviceOutput, IDeviceBacklightOutput, IDeviceLightBatchOutput, IConfigurableDevicePlugin, IDeviceFirmware, IDeviceModelCatalog, IDeviceSettingActions, IDeviceRelease
{
    public const string ForgetActionId = "forget";
    public const string Brightness = "brightness";

    private const int DefaultBrightness = 70;
    private const string NotConnected = "The deck is not connected.";

    private static readonly NumberRange Percentage = new(0, 100) { Unit = "%", UnsetValue = DefaultBrightness };
    private static readonly TimeSpan LongPressDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>A deck shows new pictures only when told to: once after the last of a batch, and at least this often during a long one.</summary>
    private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan ShowAtLeastEvery = TimeSpan.FromMilliseconds(100);

    /// <summary>The deck itself expects to hear from the computer now and then, so this is a clock and not a check.</summary>
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(10);

    private readonly Lock _sync = new();
    private readonly Lock _refreshLock = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<(string DeviceId, string ControlId), Timer> _longPressTimers = new();
    private readonly string _directory;
    private readonly IDeckSource _source;
    private IReadOnlyCollection<DeviceDefinition> _devices = [];
    private IDevicePluginContext? _context;
    private int _refreshQueued;
    private volatile bool _disposed;

    public AjazzDevicePlugin(string? directory = null)
        : this(directory, new HidDeckSource())
    {
    }

    internal AjazzDevicePlugin(string? directory, IDeckSource source)
    {
        _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckHost", "devices");
        _source = source;
        foreach (var known in LoadKnown())
        {
            if (AjazzModel.Find(known.VendorId, known.ProductId) is { } model)
            {
                _sessions[known.Id] = new Session(known.Id, model, known.Serial);
            }
        }

        _devices = BuildDefinitions();
    }

    public event EventHandler? DevicesChanged;

    public string Id => "deckhost.device.ajazz";

    public string Name => "Ajazz and rebranded decks";

    public IReadOnlyCollection<DeviceDefinition> Devices => Volatile.Read(ref _devices);

    public IDeviceOutput Output => this;

    public Task InitializeAsync(IDevicePluginContext context, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _context = context;
        _source.Changed += OnDevicesChanged;
        RefreshDevices();
        return Task.CompletedTask;
    }

    /// <summary>Every deck this plugin knows, unplugged (for the device simulator and the Plugins page).</summary>
    public IReadOnlyList<DeviceDefinition> DescribeModels() =>
        [.. AjazzModel.All.Select(static model => model.Describe(model.BaseDeviceId, isConnected: false, serial: null, firmware: null, detail: null))];

    /// <summary>The version the deck reports; there is no published way to update it.</summary>
    public DeviceFirmwareInfo? GetFirmwareInfo(string deviceId) =>
        Find(deviceId)?.Firmware is { Length: > 0 } version
            ? new DeviceFirmwareInfo(version, CanUpdate: false, "The update protocol isn't public: update the firmware with the app of the deck's maker (close DeckHost while it runs).")
            : null;

    // ---------------------------------------------------------------- settings

    public IReadOnlyList<ActionSettingDefinition> GetDeviceSettingDefinitions(string deviceId) =>
        [new ActionSettingDefinition(Brightness, "Screen brightness", ActionSettingKind.Number, Placeholder: "70") { Range = Percentage }];

    public ActionSettings GetDeviceSettings(string deviceId)
    {
        try
        {
            var path = SettingsPath(deviceId);
            return File.Exists(path) ? JsonSerializer.Deserialize<ActionSettings>(File.ReadAllText(path)) ?? ActionSettings.Empty : ActionSettings.Empty;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return ActionSettings.Empty;
        }
    }

    public string? ApplyDeviceSettings(string deviceId, ActionSettings settings)
    {
        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(SettingsPath(deviceId), JsonSerializer.Serialize(settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not save the settings: {ex.Message}";
        }

        return Find(deviceId) is { IsOpen: true } session && !SendBrightness(session, settings, out _)
            ? "The device did not accept the brightness."
            : null;
    }

    /// <summary>An unplugged deck seen before can be forgotten: it leaves the device list until it's plugged in again.</summary>
    public IReadOnlyList<DeviceSettingAction> GetSettingActions(string deviceId) =>
        Find(deviceId) is { IsOpen: false } session
            ? [new DeviceSettingAction(ForgetActionId, "Forget this device", "Removes it from the device list until it's plugged in again. Its profiles are kept for then.", $"Forget {session.Model.FullName}?")]
            : [];

    public string RunSettingAction(string deviceId, string actionId)
    {
        if (actionId != ForgetActionId)
        {
            return "Unknown action.";
        }

        lock (_sync)
        {
            if (!_sessions.TryGetValue(deviceId, out var session) || session.IsOpen)
            {
                return "Only an unplugged device can be forgotten.";
            }

            _sessions.Remove(deviceId);
            Volatile.Write(ref _devices, BuildDefinitions());
            SaveKnown();
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
        return "Forgotten. It comes back when you plug it in.";
    }

    /// <summary>Lets go of a deck so another program can use it, or takes it back.</summary>
    public void SetDeviceReleased(string deviceId, bool released)
    {
        Session? session;
        lock (_sync)
        {
            if (!_sessions.TryGetValue(deviceId, out session) || session.Released == released)
            {
                return;
            }

            session.Released = released;
        }

        if (!released)
        {
            // Open it again (off the caller's thread).
            OnDevicesChanged(this, EventArgs.Empty);
        }
        else if (session.IsOpen)
        {
            SayGoodbye(session);
            session.Close();
            _context?.Log("Info", $"{session.Model.FullName} is free for other apps now.");
        }
    }

    // ---------------------------------------------------------------- output

    public bool TryPushImage(string deviceId, string controlId, ReadOnlySpan<byte> rgba, int width, int height, out string? error)
    {
        if (Find(deviceId) is not { IsOpen: true } session)
        {
            error = NotConnected;
            return false;
        }

        var model = session.Model;
        if (model.PictureNumber(controlId) is not { } number)
        {
            error = null;
            return true;
        }

        if (!Write(session, AjazzProtocol.Picture(model, number, AjazzProtocol.EncodeJpeg(rgba, width, height, model.Rotation)), out error))
        {
            return false;
        }

        ShowSoon(session);
        return true;
    }

    public bool TrySetLight(string deviceId, string controlId, byte red, byte green, byte blue, out string? error) =>
        TrySetLights(deviceId, [new LightColor(controlId, red, green, blue)], out error);

    /// <summary>The lights under the knobs of the Pro models; one command always sets all of them.</summary>
    public bool TrySetLights(string deviceId, IReadOnlyList<LightColor> lights, out string? error)
    {
        error = null;
        if (Find(deviceId) is not { } session || session.Model.LedCount == 0)
        {
            return true;
        }

        if (!session.IsOpen)
        {
            error = NotConnected;
            return false;
        }

        byte[][] reports;
        lock (session.WriteLock)
        {
            foreach (var light in lights)
            {
                if (light.ControlId.StartsWith("encoder.", StringComparison.Ordinal)
                    && int.TryParse(light.ControlId.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out var led)
                    && led < session.Model.LedCount)
                {
                    session.LedColors[led * 3] = light.Red;
                    session.LedColors[(led * 3) + 1] = light.Green;
                    session.LedColors[(led * 3) + 2] = light.Blue;
                }
            }

            // As on the N4 Pro, which is the same hardware: all lights black brings back the deck's
            // own rainbow, so off is brightness 0.
            var level = Array.TrueForAll(session.LedColors, static value => value == 0) ? 0 : 100;
            var colors = AjazzProtocol.LedColors(session.Model, session.LedColors);
            reports = level == 0 ? [AjazzProtocol.LedBrightness(session.Model, 0)]
                : session.LedLevel == level ? [colors]
                : [AjazzProtocol.LedBrightness(session.Model, level), colors];
            session.LedLevel = level;
        }

        return Write(session, reports, out error);
    }

    /// <summary>The brightness setting, scaled down.</summary>
    public bool TrySetBacklight(string deviceId, int percent, out string? error)
    {
        error = null;
        if (Find(deviceId) is not { } session)
        {
            return true;
        }

        session.Backlight = Math.Clamp(percent, 0, 100);
        if (!session.IsOpen)
        {
            error = NotConnected;
            return false;
        }

        return SendBrightness(session, GetDeviceSettings(deviceId), out error);
    }

    public void Clear(string deviceId)
    {
        if (Find(deviceId) is not { IsOpen: true } session)
        {
            return;
        }

        Write(session, AjazzProtocol.Clear(session.Model), out _);
        if (session.Model.LedCount > 0)
        {
            TrySetLights(deviceId, [.. Enumerable.Range(0, session.Model.LedCount).Select(static led => new LightColor($"encoder.{led}", 0, 0, 0))], out _);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.Changed -= OnDevicesChanged;
        foreach (var timer in _longPressTimers.Values)
        {
            timer.Dispose();
        }

        // After a refresh that is still running, so it can't open a deck again behind our back.
        lock (_refreshLock)
        {
            List<Session> sessions;
            lock (_sync)
            {
                sessions = [.. _sessions.Values];
            }

            foreach (var session in sessions.Where(static session => session.IsOpen))
            {
                SayGoodbye(session);
                session.Close();
            }
        }
    }

    /// <summary>Tells the deck to show the pictures it got, a moment after the last one.</summary>
    private void ShowSoon(Session session)
    {
        lock (session.WriteLock)
        {
            var now = DateTime.UtcNow;
            session.WaitingSince ??= now;
            if (now - session.WaitingSince < ShowAtLeastEvery)
            {
                session.ShowTimer?.Change(ShowDelay, Timeout.InfiniteTimeSpan);
                return;
            }
        }

        Show(session);
    }

    private void Show(Session session)
    {
        lock (session.WriteLock)
        {
            if (session.WaitingSince is null)
            {
                return;
            }

            session.WaitingSince = null;
        }

        Write(session, [AjazzProtocol.Show(session.Model)], out _);
    }

    private bool SendBrightness(Session session, ActionSettings settings, out string? error) =>
        Write(session, [AjazzProtocol.Brightness(session.Model, settings.GetInt(Brightness, DefaultBrightness) * session.Backlight / 100)], out error);

    private void SayGoodbye(Session session) => Write(session, AjazzProtocol.Stop(session.Model), out _);

    /// <summary>Sends reports in one go: a picture's packets must not be mixed with another command.</summary>
    private static bool Write(Session session, IEnumerable<byte[]> reports, out string? error)
    {
        lock (session.WriteLock)
        {
            if (session.Connection is not { } connection)
            {
                error = NotConnected;
                return false;
            }

            try
            {
                foreach (var report in reports)
                {
                    connection.Write(report);
                }

                error = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
            {
                error = ex.Message;
                return false;
            }
        }
    }

    // ---------------------------------------------------------------- devices

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        // Bursts of change events (several interfaces per device): refresh once.
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            _ = Task.Delay(300).ContinueWith(_ =>
            {
                Volatile.Write(ref _refreshQueued, 0);
                RefreshDevices();
            }, TaskScheduler.Default);
        }
    }

    private void RefreshDevices()
    {
        lock (_refreshLock)
        {
            if (!_disposed)
            {
                RefreshDevicesCore();
            }
        }
    }

    private void RefreshDevicesCore()
    {
        IReadOnlyList<FoundDeck> found;
        try
        {
            found = _source.List();
        }
        catch (Exception ex)
        {
            _context?.Log("Error", $"Listing the Ajazz decks failed: {ex.Message}");
            return;
        }

        var opened = new List<Session>();
        var gone = new List<Session>();
        var changed = false;
        lock (_sync)
        {
            var present = AssignIds(found);
            foreach (var (id, deck) in present)
            {
                if (!_sessions.TryGetValue(id, out var session))
                {
                    session = new Session(id, deck.Model, deck.Serial);
                    _sessions[id] = session;
                    changed = true;
                }

                if (!session.Present)
                {
                    session.Present = true;
                    changed |= session.Released;
                }

                if (session.Lost || (session.IsOpen && session.Path != deck.Path))
                {
                    // Plugged in again before anybody saw it was gone (as after sleep): open it afresh.
                    session.Close();
                }

                session.Path = deck.Path;
                if (session.IsOpen || session.Released)
                {
                    continue;
                }

                if (deck.Open() is not { } connection)
                {
                    _context?.Log("Warning", $"Could not open {deck.Model.FullName}. Close the app of its maker, which keeps the device to itself; on Linux install the udev rule.");
                    continue;
                }

                session.Open(connection, () => Show(session), () => Write(session, [AjazzProtocol.KeepAlive(session.Model)], out _), KeepAliveInterval);
                session.Firmware = connection.ReadFirmware();
                opened.Add(session);
                changed = true;
            }

            foreach (var session in _sessions.Values.Where(session => session.Present && !present.ContainsKey(session.DeviceId)))
            {
                session.Present = false;
                changed |= session.Released;
                if (session.IsOpen)
                {
                    session.Close();
                    gone.Add(session);
                    changed = true;
                }
            }

            if (changed)
            {
                Volatile.Write(ref _devices, BuildDefinitions());
                SaveKnown();
            }
        }

        foreach (var session in gone)
        {
            _context?.ReportConnectionStatus(session.DeviceId, "Disconnected", $"{session.Model.FullName} was unplugged.");
        }

        foreach (var session in opened)
        {
            Start(session);
        }

        if (changed)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        // After the host knows the device: it draws on what is listed as connected.
        foreach (var session in opened)
        {
            _context?.ReportConnectionStatus(session.DeviceId, "Connected", Detail(session));
            _context?.RequestRedraw(session.DeviceId);
        }
    }

    private void Start(Session session)
    {
        if (session.Connection is not { } connection)
        {
            return;
        }

        if (connection.PacketSize != session.Model.PacketSize)
        {
            _context?.Log("Warning", $"{session.Model.FullName} takes packets of {connection.PacketSize} bytes, but DeckHost expected {session.Model.PacketSize}: its pictures may be wrong. Please report this.");
        }

        Write(session, AjazzProtocol.Start(session.Model), out _);
        SendBrightness(session, GetDeviceSettings(session.DeviceId), out _);
        Write(session, AjazzProtocol.Clear(session.Model), out _);
        new Thread(() => ReadLoop(session, connection)) { IsBackground = true, Name = $"Deck {session.DeviceId}" }.Start();
    }

    /// <summary>
    /// The device id of each deck found: brand and model, plus the serial number where decks have
    /// one of their own. Decks that can't be told apart get "-2" and so on, and keep the id they
    /// have while they stay plugged in.
    /// </summary>
    private Dictionary<string, FoundDeck> AssignIds(IReadOnlyList<FoundDeck> found)
    {
        var assigned = new Dictionary<string, FoundDeck>(StringComparer.OrdinalIgnoreCase);
        var waiting = new List<FoundDeck>();
        foreach (var deck in found.OrderBy(static deck => deck.Path, StringComparer.Ordinal))
        {
            var current = _sessions.Values.FirstOrDefault(session => session.Present && session.Path == deck.Path && session.Model == deck.Model);
            if (current is null || !IsIdOf(current.DeviceId, deck) || !assigned.TryAdd(current.DeviceId, deck))
            {
                waiting.Add(deck);
            }
        }

        foreach (var deck in waiting)
        {
            var id = DeviceIdFor(deck.Model, deck.Serial);
            for (var number = 2; !assigned.TryAdd(id, deck); number++)
            {
                id = string.Create(CultureInfo.InvariantCulture, $"{DeviceIdFor(deck.Model, deck.Serial)}-{number}");
            }
        }

        return assigned;

        static bool IsIdOf(string id, FoundDeck deck)
        {
            var first = DeviceIdFor(deck.Model, deck.Serial);
            return id == first || id.StartsWith(first + "-", StringComparison.Ordinal);
        }
    }

    internal static string DeviceIdFor(AjazzModel model, string? serial)
    {
        var clean = new string([.. (serial ?? string.Empty).Where(char.IsAsciiLetterOrDigit)]);
        return model.HasOwnSerial && clean.Length > 0 ? $"{model.BaseDeviceId}.{clean.ToLowerInvariant()}" : model.BaseDeviceId;
    }

    private void ReadLoop(Session session, IDeckConnection connection)
    {
        var buffer = new byte[1 + 1024];
        var reader = new AjazzInputReader(session.Model) { AcceptsReportsWithoutAck = session.Model.Protocol == 1 && session.Serial is null };
        var unknown = new HashSet<byte>();
        try
        {
            while (!_disposed && ReferenceEquals(session.Connection, connection))
            {
                var length = connection.Read(buffer);
                foreach (var input in reader.Read(buffer.AsSpan(0, Math.Max(0, length))))
                {
                    if (session.Model.ReportsRelease && (input.ControlId.StartsWith("key.", StringComparison.Ordinal) || input.ControlId.StartsWith("button.", StringComparison.Ordinal)))
                    {
                        TrackLongPress(session.DeviceId, input.ControlId, input.Event);
                    }

                    _context?.ReportInputEvent(session.DeviceId, input.ControlId, input.Event, input.Value);
                }

                if (reader.UnknownCode is { } code && unknown.Add(code))
                {
                    _context?.Log("Info", $"{session.Model.FullName} reported a control DeckHost doesn't know (code 0x{code:X2}). Please report which one you used.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
        {
            // Unplugged or closed: the device list change follows.
            if (!_disposed && ReferenceEquals(session.Connection, connection))
            {
                session.Lost = true;
                OnDevicesChanged(this, EventArgs.Empty);
            }
        }
    }

    private void TrackLongPress(string deviceId, string controlId, InputCapabilities inputEvent)
    {
        var key = (deviceId, controlId);
        if (_longPressTimers.TryRemove(key, out var previous))
        {
            previous.Dispose();
        }

        if (inputEvent != InputCapabilities.Press)
        {
            return;
        }

        Timer? timer = null;
        timer = new Timer(_ =>
        {
            if (_longPressTimers.TryRemove(new KeyValuePair<(string, string), Timer>(key, timer!)))
            {
                timer!.Dispose();
                _context?.ReportInputEvent(deviceId, controlId, InputCapabilities.LongPress, 1);
            }
        });
        _longPressTimers[key] = timer;
        timer.Change(LongPressDelay, Timeout.InfiniteTimeSpan);
    }

    private Session? Find(string deviceId)
    {
        lock (_sync)
        {
            return _sessions.GetValueOrDefault(deviceId);
        }
    }

    private IReadOnlyCollection<DeviceDefinition> BuildDefinitions() =>
        [.. _sessions.Values
            .OrderBy(static session => session.DeviceId, StringComparer.Ordinal)
            .Select(static session => session.Model.Describe(
                session.DeviceId,
                session.IsOpen || (session.Released && session.Present),
                session.Serial,
                session.Firmware,
                Detail(session)))];

    private static string Detail(Session session)
    {
        List<string> parts = [];
        if (session.Model.HasOwnSerial && session.Serial is { } serial)
        {
            parts.Add($"Serial {serial}");
        }

        if (session.Firmware is { } firmware)
        {
            parts.Add($"firmware {firmware}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : session.Model.FullName;
    }

    // ---------------------------------------------------------------- files

    private string SettingsPath(string deviceId) => Path.Combine(_directory, deviceId + ".json");

    private string KnownPath => Path.Combine(_directory, "ajazz-known.json");

    private List<KnownDeck> LoadKnown()
    {
        try
        {
            return File.Exists(KnownPath) ? JsonSerializer.Deserialize<List<KnownDeck>>(File.ReadAllText(KnownPath)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void SaveKnown()
    {
        try
        {
            Directory.CreateDirectory(_directory);
            var known = _sessions.Values.Select(static session => new KnownDeck(session.DeviceId, session.Model.VendorId, session.Model.ProductId, session.Serial)).ToList();
            File.WriteAllText(KnownPath, JsonSerializer.Serialize(known));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _context?.Log("Warning", $"Could not remember the Ajazz decks: {ex.Message}");
        }
    }

    private sealed record KnownDeck(string Id, int VendorId, int ProductId, string? Serial);

    private sealed class Session(string deviceId, AjazzModel model, string? serial)
    {
        private Timer? _keepAliveTimer;

        public string DeviceId { get; } = deviceId;

        public AjazzModel Model { get; } = model;

        public string? Serial { get; } = serial;

        /// <summary>Guards writing, and the state of what was written.</summary>
        public Lock WriteLock { get; } = new();

        public IDeckConnection? Connection { get; private set; }

        public bool IsOpen => Connection is not null;

        public string? Path { get; set; }

        /// <summary>Plugged in (whether or not DeckHost has it open).</summary>
        public bool Present { get; set; }

        /// <summary>Let go for other apps: not opened while plugged in.</summary>
        public bool Released { get; set; }

        /// <summary>Reading failed: the deck was unplugged, or lost power and came back.</summary>
        public bool Lost { get; set; }

        /// <summary>The share of the brightness setting the host asked for.</summary>
        public int Backlight { get; set; } = 100;

        public string? Firmware { get; set; }

        public byte[] LedColors { get; } = new byte[model.LedCount * 3];

        /// <summary>The brightness of the lights that was sent last; null when the deck may have any.</summary>
        public int? LedLevel { get; set; }

        /// <summary>Since when pictures wait to be shown; null when none do.</summary>
        public DateTime? WaitingSince { get; set; }

        public Timer? ShowTimer { get; private set; }

        public void Open(IDeckConnection connection, Action show, Action keepAlive, TimeSpan keepAliveInterval)
        {
            lock (WriteLock)
            {
                Connection = connection;
                LedLevel = null;
                WaitingSince = null;
                ShowTimer = new Timer(_ => show(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                _keepAliveTimer = Model.NeedsKeepAlive ? new Timer(_ => keepAlive(), null, keepAliveInterval, keepAliveInterval) : null;
            }
        }

        public void Close()
        {
            IDeckConnection? connection;
            lock (WriteLock)
            {
                connection = Connection;
                Connection = null;
                Lost = false;
                ShowTimer?.Dispose();
                ShowTimer = null;
                _keepAliveTimer?.Dispose();
                _keepAliveTimer = null;
            }

            connection?.Dispose();
        }
    }
}
