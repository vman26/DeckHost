using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using DeckHost.App.Sharing;
using DeckHost.Device.Hid;

namespace DeckHost.App.ViewModels;

/// <summary>
/// The device creator: makes a USB device DeckHost doesn't know into a deck. Pick the device, then
/// add its keys and knobs by pressing and turning them (<see cref="HidLearner"/> works out where they
/// show up in the device's reports), place them as they sit on the device, and save: the device
/// joins the device picker with its own profiles (<see cref="HidDevicePlugin"/>, which reads the saved files: <see cref="IHidDescriptionStore"/>).
/// </summary>
public sealed partial class DeviceCreatorViewModel : ViewModelBase, IDisposable
{
    public const double KeySize = 72;
    public const double KnobSize = 56;
    public const double Gap = 14;

    /// <summary>How long before "Add" counts as the device being left alone.</summary>
    private static readonly TimeSpan IdleWindow = TimeSpan.FromSeconds(1.5);

    /// <summary>Knob learning ends after this many changed reports (or Done).</summary>
    private const int KnobReports = 8;

    private readonly IHidDescriptionStore? _plugin;
    private readonly IHidDeviceSource _source;
    private readonly SharedDeviceFinder? _shared;
    private readonly Action<Action> _post;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<(DateTimeOffset Time, byte[] Report)> _recent = [];
    private byte[]? _restingReport;
    private readonly List<byte[]> _learnIdle = [];
    private readonly List<byte[]> _learnActive = [];
    private IDisposable? _listener;
    private HidInputParser? _liveParser;
    private HidDeviceItem? _selectedHardware;
    private CreatorControlViewModel? _selectedControl;
    private LearnMode _learning;
    private string _name = T("My USB device");
    private string _lastReport = string.Empty;
    private string _status = T("Pick the device in the list. Plug it in first; it shows up after Refresh.");
    private string? _editingId;
    private SharedDevice? _trying;
    private (string? Maker, string? Model) _made;
    private int _reportCount;
    private int _columns = 4;

    public DeviceCreatorViewModel(IHidDescriptionStore? plugin, IHidDeviceSource source, Action<Action>? post = null, Func<DateTimeOffset>? clock = null, SharedDeviceFinder? shared = null)
    {
        _shared = shared;
        _plugin = plugin;
        _source = source;
        _post = post ?? (action => Avalonia.Threading.Dispatcher.UIThread.Post(action));
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
        RefreshHardware();
    }

    private enum LearnMode
    {
        None,
        Key,
        Knob,
        KnobPress,
    }

    // ---------------------------------------------------------------- the device

    public ObservableCollection<HidDeviceItem> Hardware { get; } = [];

    public IReadOnlyList<HidDeviceDescription> SavedDevices => _plugin?.Descriptions ?? [];

    public bool HasSavedDevices => SavedDevices.Count > 0;

    public HidDeviceItem? SelectedHardware
    {
        get => _selectedHardware;
        set
        {
            if (!SetProperty(ref _selectedHardware, value))
            {
                return;
            }

            Listen();
            _ = FindSharedAsync();
            OnPropertyChanged(nameof(HasHardware));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(UdevRule));
            OnPropertyChanged(nameof(ShowUdevRule));
        }
    }

    public bool HasHardware => _selectedHardware is not null;

    [RelayCommand]
    public void RefreshHardware()
    {
        var path = _selectedHardware?.Info.Path;
        Hardware.Clear();
        foreach (var info in _source.List())
        {
            Hardware.Add(new HidDeviceItem(info));
        }

        if (path is not null && Hardware.FirstOrDefault(item => item.Info.Path == path) is { } same)
        {
            _selectedHardware = same;
            OnPropertyChanged(nameof(SelectedHardware));
        }

        if (Hardware.Count == 0)
        {
            Status = T("No USB HID devices found. Plug the device in and click Refresh.");
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value))
            {
                OnPropertyChanged(nameof(CanSave));
                OnPropertyChanged(nameof(UdevInstructions));
            }
        }
    }

    public string LastReport
    {
        get => _lastReport;
        private set => SetProperty(ref _lastReport, value);
    }

    public string ReportInfo => _reportCount == 0
        ? T("Nothing received yet: press a key on the device.")
        : Plural(_reportCount, $"{_reportCount} report received. The last one:", $"{_reportCount} reports received. The last one:");

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    // ---------------------------------------------------------------- devices other people taught DeckHost

    /// <summary>The page that shares a saved device.</summary>
    internal ShareDeviceViewModel CreateShare(HidDeviceDescription device)
    {
        // Saved before DeckHost kept it: what the device calls itself, when it is plugged in now.
        var hardware = Hardware.FirstOrDefault(item => device.IsFor(item.Info.VendorId, item.Info.ProductId, item.Info.UsagePage, item.Info.Usage));
        return new ShareDeviceViewModel(device with { UsbName = device.UsbName ?? hardware?.Info.Name }, _shared, hardware?.Info.Manufacturer);
    }

    /// <summary>The shared devices the picked one can be.</summary>
    public IReadOnlyList<SharedDevice> SharedMatches
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(HasSharedMatches));
                OnPropertyChanged(nameof(SharedMatchesHint));
            }
        }
    } = [];

    public bool HasSharedMatches => SharedMatches.Count > 0;

    public string SharedMatchesHint => SharedMatches.Count > 1
        ? T("Several devices use the same USB ids. Pick the one with the name on yours, then press its keys to check.")
        : T("Somebody already taught DeckHost this device. Take it over, then press its keys to check.");

    /// <summary>The list for the picked device; nothing when it can't be read, since everything here works without it.</summary>
    internal async Task FindSharedAsync()
    {
        SharedMatches = [];
        if (_shared is not { IsOn: true } || _selectedHardware is not { } item || item.Info.IsKnownDeck)
        {
            return;
        }

        try
        {
            var list = await _shared.ListAsync();
            if (ReferenceEquals(item, _selectedHardware))
            {
                SharedMatches = SharedDeviceFinder.MatchesOf(item.Info, list);
            }
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or System.IO.IOException or OperationCanceledException or ObjectDisposedException or SharedDeviceException)
        {
            // Offline: teach it by hand.
        }
    }

    /// <summary>Picks a recognized device and puts what is known about it on the canvas, to be checked.</summary>
    public void Check(RecognizedDevice recognized)
    {
        ArgumentNullException.ThrowIfNull(recognized);
        RefreshHardware();
        if (Hardware.FirstOrDefault(item => item.Info.Path == recognized.Hardware.Path) is not { } hardware)
        {
            Status = T("The device was unplugged. Plug it in and click Refresh.");
            return;
        }

        New();
        SelectedHardware = hardware;
        TakeOver(recognized.Matches[0]);
    }

    /// <summary>Puts a shared device's keys and knobs on the canvas. Nothing is saved until Save device.</summary>
    [RelayCommand]
    private void TakeOver(SharedDevice device)
    {
        StopLearning();
        var description = device.ToDescription();
        _trying = device;
        _made = (device.Maker, device.Model);
        Name = description.Name;
        Show(description);
        Status = CheckText;
    }

    /// <summary>How far checking a shared device is: every control has to answer once.</summary>
    private string CheckText
    {
        get
        {
            var seen = Controls.Count(static control => control.WasUsed);
            return seen == Controls.Count
                ? T("Everything works. Click Save device.")
                : T($"Press each key and turn each knob: it lights up here when it is right ({seen} of {Controls.Count} so far). Then click Save device.")
                    + (_trying?.Notes is { } notes ? Environment.NewLine + notes : string.Empty);
        }
    }

    private void Show(HidDeviceDescription description)
    {
        Controls.Clear();
        SelectedControl = null;
        foreach (var control in description.Controls)
        {
            Controls.Add(CreatorControlViewModel.From(this, control));
        }

        OnPropertyChanged(nameof(HasControls));
        OnPropertyChanged(nameof(CanSave));
        OnControlMoved();
        Rebuild();
    }

    private void Listen()
    {
        _listener?.Dispose();
        _listener = null;
        _recent.Clear();
        _restingReport = null;
        _reportCount = 0;
        LastReport = string.Empty;
        OnPropertyChanged(nameof(ReportInfo));
        StopLearning();
        if (_selectedHardware is not { } item)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_editingId) && (_name == T("My USB device") || string.IsNullOrWhiteSpace(_name)))
        {
            Name = item.Info.Name;
        }

        Status = item.Warning ?? T("Listening. Press a key on the device to see its reports, then add the keys and knobs one by one.");
        _listener = _source.Listen(item.Info.Path, report => _post(() => OnReport(report)), message => _post(() => Status = message + (OperatingSystem.IsLinux() ? T(" The rule below gives DeckHost access.") : string.Empty)));
    }

    /// <summary>A report from the device (on the UI thread).</summary>
    internal void OnReport(byte[] report)
    {
        var now = _clock();
        _recent.Add((now, report));
        _recent.RemoveAll(entry => now - entry.Time > IdleWindow);
        _restingReport = report;
        _reportCount++;
        LastReport = string.Join(' ', report.Select(static value => value.ToString("X2", CultureInfo.InvariantCulture)));
        OnPropertyChanged(nameof(ReportInfo));

        if (_learning != LearnMode.None)
        {
            Learn(report);
            return;
        }

        ShowLive(report);
    }

    // ---------------------------------------------------------------- learning

    public bool IsLearning => _learning != LearnMode.None;

    public bool IsLearningKnob => _learning == LearnMode.Knob;

    public bool CanAdd => HasHardware && !IsLearning;

    [RelayCommand]
    private void AddKey() => StartLearning(LearnMode.Key, T("Press the key now (and let go)."));

    [RelayCommand]
    private void AddKnob() => StartLearning(LearnMode.Knob, T("Turn the knob to the right (clockwise) a few clicks, then click Done."));

    [RelayCommand]
    private void LearnPress()
    {
        if (SelectedControl is { IsKnob: true })
        {
            StartLearning(LearnMode.KnobPress, T($"Push {SelectedControl.Name} now."));
        }
    }

    [RelayCommand]
    private void DoneTurning()
    {
        if (_learning == LearnMode.Knob)
        {
            FinishKnob();
        }
    }

    [RelayCommand]
    private void CancelLearning()
    {
        StopLearning();
        Status = "Cancelled.";
    }

    private void StartLearning(LearnMode mode, string prompt)
    {
        if (!HasHardware)
        {
            return;
        }

        // What came in just before is the device at rest. Reports are only dropped when a new one
        // arrives, so drop the old ones here too: a key pressed a few seconds ago to look at the
        // reports would otherwise count as noise and could not be added. With nothing recent, the
        // latest report (a device that only sends when something changes) is the resting state.
        var now = _clock();
        _recent.RemoveAll(entry => now - entry.Time > IdleWindow);
        _learnIdle.Clear();
        _learnIdle.AddRange(_recent.Select(static entry => entry.Report));
        if (_learnIdle.Count == 0 && _restingReport is not null)
        {
            _learnIdle.Add(_restingReport);
        }

        _learnActive.Clear();
        _learning = mode;
        Status = prompt;
        RaiseLearning();
    }

    private void StopLearning()
    {
        if (_learning != LearnMode.None)
        {
            // What the user did for this control isn't "the device at rest" for the next one (the
            // latest report is the pressed key: the release that follows becomes the resting one).
            _recent.Clear();
            _restingReport = null;
        }

        _learning = LearnMode.None;
        _learnActive.Clear();
        RaiseLearning();
    }

    private void RaiseLearning()
    {
        OnPropertyChanged(nameof(IsLearning));
        OnPropertyChanged(nameof(IsLearningKnob));
        OnPropertyChanged(nameof(CanAdd));
    }

    private void Learn(byte[] report)
    {
        _learnActive.Add(report);
        switch (_learning)
        {
            case LearnMode.Key or LearnMode.KnobPress when HidLearner.LearnKey(_learnIdle, _learnActive) is { } input:
                if (FindByInput(input) is { } existing)
                {
                    StopLearning();
                    Status = T($"That's {existing.Name}, which is already there. Press Add again for another one.");
                    return;
                }

                if (_learning == LearnMode.KnobPress && SelectedControl is { } knob)
                {
                    knob.Press = input;
                    Status = T($"{knob.Name} can be pushed now ({input.Describe()}).");
                }
                else
                {
                    var key = AddControl(HidControlKind.Key, input);
                    Status = T($"Added {key.Name} ({input.Describe()}). Press Add key for the next one.");
                }

                StopLearning();
                Rebuild();
                break;
            case LearnMode.Key or LearnMode.KnobPress when ChangedOnlyInNoise(report):
                // Something changed, but in bits that moved just before: the key itself, pressed
                // to look at the reports a moment ago. Learning goes on (a stream of changing
                // values would show this for every report); Cancel and Add key starts over.
                Status = T("That looks like the key you pressed just before. Let go, wait a few seconds and try again: click Cancel, then Add key, then press the key.");
                break;
            case LearnMode.Knob when _learnActive.Count >= KnobReports:
                FinishKnob();
                break;
        }
    }

    /// <summary>The report differs from the device at rest, but only in bits that moved during the rest window.</summary>
    private bool ChangedOnlyInNoise(byte[] report)
    {
        // A few reports at rest are a key pressed and let go; more is a device that streams values.
        if (_learnIdle.Count is < 2 or > 4)
        {
            return false;
        }

        var rest = _learnIdle.LastOrDefault(candidate => candidate.Length == report.Length && candidate[0] == report[0]);
        if (rest is null)
        {
            return false;
        }

        for (var index = 1; index < report.Length; index++)
        {
            if (report[index] != rest[index])
            {
                return true;
            }
        }

        return false;
    }

    private void FinishKnob()
    {
        var input = HidLearner.LearnKnob(_learnIdle, _learnActive);
        StopLearning();
        if (input is null)
        {
            Status = T("Nothing changed while turning. Try again, or the knob may send key presses (add it as two keys).");
            return;
        }

        var knob = AddControl(HidControlKind.Knob, input);
        Status = T($"Added {knob.Name} ({input.Describe()}). If it can be pushed, select it and click Learn push.");
        Rebuild();
    }

    private CreatorControlViewModel? FindByInput(HidInput input) =>
        Controls.FirstOrDefault(control => control.Input == input || control.Press == input);

    // ---------------------------------------------------------------- controls and layout

    public ObservableCollection<CreatorControlViewModel> Controls { get; } = [];

    public bool HasControls => Controls.Count > 0;

    public CreatorControlViewModel? SelectedControl
    {
        get => _selectedControl;
        set
        {
            var old = _selectedControl;
            if (SetProperty(ref _selectedControl, value))
            {
                if (old is not null)
                {
                    old.IsSelected = false;
                }

                if (value is not null)
                {
                    value.IsSelected = true;
                }

                foreach (var other in Controls.Where(control => !ReferenceEquals(control, value) && control.IsSelected))
                {
                    other.IsSelected = false;
                }

                OnPropertyChanged(nameof(HasSelectedControl));
                OnPropertyChanged(nameof(SelectedIsKnob));
                OnSelectionChanged();
            }
        }
    }

    /// <summary>Selects just this control, also when it is the one that was selected last in a several selection.</summary>
    public void SelectOnly(CreatorControlViewModel control)
    {
        SelectedControl = control;
        control.IsSelected = true;
        foreach (var other in Controls.Where(other => !ReferenceEquals(other, control) && other.IsSelected))
        {
            other.IsSelected = false;
        }

        OnSelectionChanged();
    }

    /// <summary>Every selected control (Ctrl or Shift and a click adds one).</summary>
    public IReadOnlyList<CreatorControlViewModel> SelectedControls => [.. Controls.Where(static control => control.IsSelected)];

    /// <summary>Two or more are selected: they can be lined up.</summary>
    public bool HasSeveralSelected => Controls.Count(static control => control.IsSelected) >= 2;

    /// <summary>Three or more are selected: they can be spread evenly.</summary>
    public bool CanDistribute => Controls.Count(static control => control.IsSelected) >= 3;

    /// <summary>Adds the control to the selection, or takes it out when it is already in.</summary>
    public void ToggleSelection(CreatorControlViewModel control)
    {
        if (!control.IsSelected)
        {
            control.IsSelected = true;
            _selectedControl = control;
        }
        else if (Controls.Count(static other => other.IsSelected) > 1)
        {
            control.IsSelected = false;
            if (ReferenceEquals(_selectedControl, control))
            {
                _selectedControl = Controls.LastOrDefault(static other => other.IsSelected);
            }
        }

        OnPropertyChanged(nameof(SelectedControl));
        OnPropertyChanged(nameof(HasSelectedControl));
        OnPropertyChanged(nameof(SelectedIsKnob));
        OnSelectionChanged();
    }

    private void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSeveralSelected));
        OnPropertyChanged(nameof(CanDistribute));
    }

    /// <summary>
    /// Selects the controls that touch <paramref name="area"/> (a drag selection on the canvas); with <paramref name="add"/> they join the
    /// controls that are selected already.
    /// </summary>
    public void SelectWithin(SnapRect area, bool add)
    {
        var hit = Controls.Where(control => control.X < area.Right && control.X + control.Width > area.X &&
                                            control.Y < area.Bottom && control.Y + control.Height > area.Y).ToList();
        if (!add)
        {
            foreach (var control in Controls.Where(control => control.IsSelected && !hit.Contains(control)))
            {
                control.IsSelected = false;
            }
        }

        foreach (var control in hit)
        {
            control.IsSelected = true;
        }

        _selectedControl = hit.Count > 0 ? hit[^1] : Controls.LastOrDefault(static control => control.IsSelected);
        OnPropertyChanged(nameof(SelectedControl));
        OnPropertyChanged(nameof(HasSelectedControl));
        OnPropertyChanged(nameof(SelectedIsKnob));
        OnSelectionChanged();
    }

    /// <summary>Selects every key and knob (the canvas's right-click menu).</summary>
    [RelayCommand]
    public void SelectAll() => SelectWithin(new SnapRect(0, 0, double.MaxValue / 4, double.MaxValue / 4), add: false);

    /// <summary>The snap lines to draw while something is being dragged.</summary>
    public ObservableCollection<CreatorGuide> Guides { get; } = [];

    /// <summary>
    /// Moves the dragged control (and the rest of the selection with it) to where the pointer puts it, snapping its edges and
    /// centers to the other controls and to even spacing unless <paramref name="snap"/> is off.
    /// </summary>
    public void DragTo(CreatorControlViewModel dragged, double x, double y, bool snap)
    {
        var group = dragged.IsSelected ? SelectedControls : [dragged];
        var left = group.Min(static control => control.X);
        var top = group.Min(static control => control.Y);
        var right = group.Max(static control => control.X + control.Width);
        var bottom = group.Max(static control => control.Y + control.Height);
        var wantedX = Math.Max(0, x) - dragged.X + left;
        var wantedY = Math.Max(0, y) - dragged.Y + top;
        var rect = new SnapRect(wantedX, wantedY, right - left, bottom - top);

        Guides.Clear();
        if (snap)
        {
            var others = Controls.Where(control => !group.Contains(control)).Select(static control => new SnapRect(control.X, control.Y, control.Width, control.Height)).ToList();
            var result = LayoutSnapping.Snap(rect, others);
            foreach (var guide in result.Guides)
            {
                Guides.Add(guide.Vertical
                    ? new CreatorGuide(guide.Position, guide.From, 1, guide.To - guide.From)
                    : new CreatorGuide(guide.From, guide.Position, guide.To - guide.From, 1));
            }

            rect = rect with { X = result.X, Y = result.Y };
        }

        // Without snapping the group's corner goes on the 4-unit grid; what snapped is placed exactly. Either way the controls keep their places in the group.
        var dx = (snap ? Math.Round(rect.X) : Math.Round(rect.X / 4) * 4) - left;
        var dy = (snap ? Math.Round(rect.Y) : Math.Round(rect.Y / 4) * 4) - top;
        foreach (var control in group)
        {
            control.MoveTo(control.X + dx, control.Y + dy, toGrid: false);
        }
    }

    /// <summary>The drag ended: the guides go and the ids follow the new reading order.</summary>
    public void EndDrag()
    {
        Guides.Clear();
        Rebuild();
    }

    /// <summary>Lines the selected controls up (<c>Left</c>, <c>CenterHorizontally</c>, <c>Right</c>, <c>Top</c>, <c>CenterVertically</c>, <c>Bottom</c>).</summary>
    [RelayCommand]
    private void Align(string alignment)
    {
        if (!Enum.TryParse<LayoutAlignment>(alignment, out var mode))
        {
            return;
        }

        var group = SelectedControls;
        var moved = LayoutSnapping.Align([.. group.Select(static control => new SnapRect(control.X, control.Y, control.Width, control.Height))], mode);
        Place(group, moved);
    }

    /// <summary>Spreads three or more selected controls evenly (<c>Horizontally</c> or <c>Vertically</c>).</summary>
    [RelayCommand]
    private void Distribute(string direction)
    {
        var group = SelectedControls;
        var moved = LayoutSnapping.Distribute([.. group.Select(static control => new SnapRect(control.X, control.Y, control.Width, control.Height))], direction == "Horizontally");
        Place(group, moved);
    }

    private void Place(IReadOnlyList<CreatorControlViewModel> group, IReadOnlyList<(double X, double Y)> positions)
    {
        for (var index = 0; index < group.Count; index++)
        {
            group[index].MoveTo(positions[index].X, positions[index].Y, toGrid: false);
        }

        Rebuild();
    }

    public bool HasSelectedControl => _selectedControl is not null;

    public bool SelectedIsKnob => _selectedControl?.IsKnob == true;

    /// <summary>Keys per row for Arrange.</summary>
    public int Columns
    {
        get => _columns;
        set
        {
            if (SetProperty(ref _columns, Math.Clamp(value, 1, 16)))
            {
                OnPropertyChanged(nameof(ColumnsValue));
            }
        }
    }

    /// <summary><see cref="Columns"/> for the number box (which works in decimals).</summary>
    public decimal? ColumnsValue
    {
        get => _columns;
        set => Columns = (int)(value ?? 4);
    }

    private CreatorControlViewModel AddControl(HidControlKind kind, HidInput input)
    {
        var keys = Controls.Count(static control => !control.IsKnob);
        var knobs = Controls.Count(static control => control.IsKnob);
        var (x, y) = kind == HidControlKind.Key
            ? ((keys % Columns) * (KeySize + Gap), (keys / Columns) * (KeySize + Gap))
            : (knobs * (KeySize + Gap) + ((KeySize - KnobSize) / 2), (Math.Max(1, (keys + Columns - 1) / Columns) * (KeySize + Gap)) + 8);
        var control = new CreatorControlViewModel(this, kind, kind == HidControlKind.Key ? T($"Key {keys + 1}") : T($"Knob {knobs + 1}"), input, x, y);
        Controls.Add(control);
        SelectedControl = control;
        OnPropertyChanged(nameof(HasControls));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
        return control;
    }

    /// <summary>Removes the selected control, or all of them when several are selected.</summary>
    [RelayCommand]
    public void RemoveControl()
    {
        var selected = SelectedControls;
        if (selected.Count == 0 && SelectedControl is { } single)
        {
            selected = [single];
        }

        if (selected.Count == 0)
        {
            return;
        }

        foreach (var control in selected)
        {
            Controls.Remove(control);
        }

        SelectedControl = Controls.LastOrDefault();
        OnPropertyChanged(nameof(HasControls));
        OnPropertyChanged(nameof(CanSave));
        Rebuild();
    }

    /// <summary>
    /// Tidies the layout: keys into a grid of <see cref="Columns"/>, knobs in a row below. The order the controls
    /// have now (their reading order, which is what the ids follow) is kept, so no control changes its id.
    /// </summary>
    [RelayCommand]
    public void Arrange()
    {
        var keys = KeysInReadingOrder();
        for (var index = 0; index < keys.Count; index++)
        {
            keys[index].MoveTo((index % Columns) * (KeySize + Gap), (index / Columns) * (KeySize + Gap));
        }

        var top = Math.Max(1, (keys.Count + Columns - 1) / Columns) * (KeySize + Gap) + 8;
        var knobs = KnobsInReadingOrder();
        for (var index = 0; index < knobs.Count; index++)
        {
            knobs[index].MoveTo(index * (KeySize + Gap) + ((KeySize - KnobSize) / 2), keys.Count == 0 ? 0 : top);
        }

        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
    }

    private List<CreatorControlViewModel> KeysInReadingOrder() =>
        [.. Controls.Where(static control => !control.IsKnob)
            .OrderBy(static control => Math.Round(control.Y / (KeySize / 2)))
            .ThenBy(static control => control.X)];

    private List<CreatorControlViewModel> KnobsInReadingOrder() =>
        [.. Controls.Where(static control => control.IsKnob).OrderBy(static control => control.X).ThenBy(static control => control.Y)];

    public double CanvasWidth => Math.Max(480, Controls.Select(static control => control.X + control.Width).DefaultIfEmpty(0).Max() + 40);

    public double CanvasHeight => Math.Max(260, Controls.Select(static control => control.Y + control.Height).DefaultIfEmpty(0).Max() + 40);

    internal void OnControlMoved()
    {
        OnPropertyChanged(nameof(CanvasWidth));
        OnPropertyChanged(nameof(CanvasHeight));
    }

    /// <summary>Lights up the keys that are down and shows knob turns, as the reports come in.</summary>
    private void ShowLive(byte[] report)
    {
        if (_liveParser is null)
        {
            return;
        }

        var used = false;
        foreach (var input in _liveParser.Parse(report))
        {
            if (Controls.FirstOrDefault(control => control.Id == input.ControlId) is { } control)
            {
                used |= !control.WasUsed;
                control.ShowInput(input);
            }
        }

        if (used && _trying is not null)
        {
            Status = CheckText;
        }
    }

    /// <summary>Ids by layout (keys in reading order, knobs left to right) and a fresh live parser.</summary>
    internal void Rebuild()
    {
        var keys = KeysInReadingOrder();
        for (var index = 0; index < keys.Count; index++)
        {
            keys[index].Id = string.Create(CultureInfo.InvariantCulture, $"key.{index}");
        }

        var knobs = KnobsInReadingOrder();
        for (var index = 0; index < knobs.Count; index++)
        {
            knobs[index].Id = string.Create(CultureInfo.InvariantCulture, $"encoder.{index}");
        }

        _liveParser = new HidInputParser(BuildDescription());
    }

    // ---------------------------------------------------------------- saving

    public bool CanSave => HasHardware && HasControls && !string.IsNullOrWhiteSpace(Name);

    public HidDeviceDescription BuildDescription()
    {
        var info = _selectedHardware?.Info;
        return new HidDeviceDescription(
            _editingId ?? _trying?.Id ?? HidDeviceDescription.MakeId(Name),
            Name.Trim(),
            info?.VendorId ?? 0,
            info?.ProductId ?? 0,
            [.. Controls.OrderBy(static control => control.IsKnob).ThenBy(static control => NumberOf(control.Id)).Select(static control => control.ToModel())])
        {
            UsagePage = info?.UsagePage,
            Usage = info?.Usage,
            Maker = _made.Maker,
            Model = _made.Model,
            UsbName = info?.Name,
        };
    }

    private static int NumberOf(string id) =>
        int.TryParse(id.AsSpan(id.IndexOf('.', StringComparison.Ordinal) + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : int.MaxValue;

    [RelayCommand]
    private void Save()
    {
        if (!CanSave || _plugin is null)
        {
            return;
        }

        Rebuild();
        var description = BuildDescription();
        if (_editingId is null)
        {
            description = description with { Id = FreeId(description.Id) };
        }

        try
        {
            _plugin.Save(description);
            _editingId = description.Id;
            _trying = null;
            _ = _shared?.LookAsync();
            OnPropertyChanged(nameof(SavedDevices));
            OnPropertyChanged(nameof(HasSavedDevices));
            Status = T($"Saved {description.Name}. It's in the device picker in the header, with its own profiles.")
                + (OperatingSystem.IsLinux() ? T(" On Linux, install the device rule below once.") : string.Empty);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Status = T($"Couldn't save: {ex.Message}");
        }
    }

    /// <summary>A new device never takes the place of another one that has the same name.</summary>
    private string FreeId(string wanted)
    {
        var taken = SavedDevices.Select(static device => device.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = wanted;
        for (var number = 2; taken.Contains(id); number++)
        {
            id = string.Create(CultureInfo.InvariantCulture, $"{wanted}-{number}");
        }

        return id;
    }

    /// <summary>Opens a saved device for changes (its hardware is picked when it's plugged in).</summary>
    [RelayCommand]
    private void Edit(HidDeviceDescription description)
    {
        _editingId = description.Id;
        _trying = null;
        _made = (description.Maker, description.Model);
        Name = description.Name;
        Show(description);
        SelectedHardware = Hardware.FirstOrDefault(item => description.IsFor(item.Info.VendorId, item.Info.ProductId, item.Info.UsagePage, item.Info.Usage));
        Status = SelectedHardware is null ? T($"Editing {description.Name}. Plug it in and click Refresh to test or add controls.") : T($"Editing {description.Name}.");
    }

    [RelayCommand]
    private void Delete(HidDeviceDescription description)
    {
        _plugin?.Delete(description.Id);
        if (_editingId == description.Id)
        {
            _editingId = null;
        }

        _ = _shared?.LookAsync();

        OnPropertyChanged(nameof(SavedDevices));
        OnPropertyChanged(nameof(HasSavedDevices));
        Status = T($"Removed {description.Name}. Its profiles stay saved in case you add it again.");
    }

    [RelayCommand]
    private void New()
    {
        _editingId = null;
        _trying = null;
        _made = default;
        Controls.Clear();
        SelectedControl = null;
        Name = _selectedHardware?.Info.Name ?? T("My USB device");
        OnPropertyChanged(nameof(HasControls));
        OnPropertyChanged(nameof(CanSave));
        Rebuild();
        Status = T("A new device: add its keys and knobs.");
    }

    /// <summary>On Linux: the udev rule that lets DeckHost open the device without root.</summary>
    public string UdevRule => _selectedHardware is { } item
        ? string.Create(CultureInfo.InvariantCulture, $"SUBSYSTEM==\"hidraw\", ATTRS{{idVendor}}==\"{item.Info.VendorId:x4}\", ATTRS{{idProduct}}==\"{item.Info.ProductId:x4}\", MODE=\"0660\", TAG+=\"uaccess\"")
        : string.Empty;

    public string UdevInstructions => T($"Save it as /etc/udev/rules.d/70-deckhost-{HidDeviceDescription.MakeId(Name)}.rules, run: sudo udevadm control --reload && sudo udevadm trigger, then plug the device in again.");

    public bool ShowUdevRule => OperatingSystem.IsLinux() && HasHardware;

    /// <summary>Listens again after <see cref="Dispose"/> (the page came back).</summary>
    public void Resume()
    {
        if (_listener is null && _selectedHardware is not null)
        {
            Listen();
        }
    }

    public void Dispose()
    {
        _listener?.Dispose();
        _listener = null;
    }
}

/// <summary>A HID interface in the creator's list.</summary>
public sealed class HidDeviceItem(HidDeviceInfo info)
{
    public HidDeviceInfo Info { get; } = info;

    public string Label => $"{Info.Name}{(Info.Manufacturer is { } maker && !Info.Name.Contains(maker, StringComparison.OrdinalIgnoreCase) ? $" ({maker})" : string.Empty)}";

    public string Details => $"{Info.Ids} · {Info.Kind}";

    /// <summary>Why this one may not work, or null.</summary>
    public string? Warning => Info.IsKnownDeck
        ? T("DeckHost already drives Elgato Stream Decks: pick another device.")
        : Info.IsReservedOnWindows && OperatingSystem.IsWindows()
            ? T("Windows keeps keyboards and mice to itself, so DeckHost can't read this interface. Many macro pads have a second, vendor-defined interface in the list: try that one.")
            : null;
}

/// <summary>A control in the creator: what it is, where it sits and where its input shows up.</summary>
public sealed partial class CreatorControlViewModel : ViewModelBase
{
    private readonly DeviceCreatorViewModel _owner;
    private string _name;
    private string _id = string.Empty;
    private double _x;
    private double _y;
    private bool _isSelected;
    private bool _isDown;
    private string _activity = string.Empty;
    private HidInput? _press;

    public CreatorControlViewModel(DeviceCreatorViewModel owner, HidControlKind kind, string name, HidInput input, double x, double y)
    {
        _owner = owner;
        Kind = kind;
        _name = name;
        Input = input;
        _x = x;
        _y = y;
    }

    internal static CreatorControlViewModel From(DeviceCreatorViewModel owner, HidControl control) =>
        new(owner, control.Kind, control.Name, control.Input, control.X, control.Y) { Id = control.Id, Press = control.Press };

    public HidControlKind Kind { get; }

    public HidInput Input { get; }

    public HidInput? Press
    {
        get => _press;
        set
        {
            if (SetProperty(ref _press, value))
            {
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public bool IsKnob => Kind == HidControlKind.Knob;

    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public double Width => IsKnob ? DeviceCreatorViewModel.KnobSize : DeviceCreatorViewModel.KeySize;

    public double Height => Width;

    public Avalonia.CornerRadius CornerRadius => new(IsKnob ? Width / 2 : 10);

    public double X
    {
        get => _x;
        set => SetProperty(ref _x, value);
    }

    public double Y
    {
        get => _y;
        set => SetProperty(ref _y, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>The key is down right now (live from the device).</summary>
    public bool IsDown
    {
        get => _isDown;
        private set => SetProperty(ref _isDown, value);
    }

    /// <summary>The last turn, "↻ +2", shown on knobs.</summary>
    public string Activity
    {
        get => _activity;
        private set => SetProperty(ref _activity, value);
    }

    /// <summary>It answered since it was put here: a shared device is checked this way.</summary>
    public bool WasUsed { get; private set; }

    public string Summary => Input.Describe() + (Press is { } press ? T($"; push: {press.Describe()}") : string.Empty);

    /// <summary>Moves it (snapped to a 4-unit grid, never off the canvas's top-left).</summary>
    public void MoveTo(double x, double y, bool toGrid = true)
    {
        X = Math.Max(0, toGrid ? Math.Round(x / 4) * 4 : Math.Round(x));
        Y = Math.Max(0, toGrid ? Math.Round(y / 4) * 4 : Math.Round(y));
        _owner.OnControlMoved();
    }

    /// <summary>A drag ended: ids follow the new reading order.</summary>
    public void Dropped() => _owner.EndDrag();

    internal void ShowInput(HidInputEvent input)
    {
        WasUsed = true;
        switch (input.Event)
        {
            case Contracts.Enums.InputCapabilities.Press:
                IsDown = true;
                break;
            case Contracts.Enums.InputCapabilities.Release:
                IsDown = false;
                break;
            case Contracts.Enums.InputCapabilities.Rotate:
                Activity = input.Value > 0 ? $"↻ +{input.Value}" : $"↺ {input.Value}";
                break;
        }
    }

    public HidControl ToModel() => new(Id, Name.Trim().Length == 0 ? Id : Name.Trim(), Kind, X, Y, Width, Height, Input) { Press = Press };
}

/// <summary>A thin line the creator draws while a control snaps (position and size on the canvas).</summary>
public sealed record CreatorGuide(double Left, double Top, double Width, double Height);
