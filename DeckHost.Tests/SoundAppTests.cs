using DeckHost.App.Platform;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.State;

namespace DeckHost.Tests;

/// <summary>Sound App: which app is on which key, picking one, its volume keys, hiding and pinning.</summary>
public sealed class SoundAppTests : IDisposable
{
    private const string Device = "dev";
    private const string Page = "page";
    private const string FirstKey = "key.0";
    private const string Knob = "encoder.0";
    private const double StartLevel = 0.5;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly string _folder = Directory.CreateTempSubdirectory("deckhost-sound-").FullName;
    private readonly SoundAppOptionsStore _options;
    private readonly SoundAppDeck _deck;
    private long _now;

    public SoundAppTests()
    {
        _options = new SoundAppOptionsStore(OptionsPath);
        _deck = new SoundAppDeck(() => _now);
    }

    private string OptionsPath => Path.Combine(_folder, "sound-apps.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static AudioApp[] Apps(params string[] names) => [.. names.Select(static name => new AudioApp(name, name, StartLevel, false))];

    private void AppearKeys(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _deck.Appear(Device, Page, $"key.{i}", string.Empty);
        }
    }

    private SoundAppPlace Place(string control, AudioApp[] apps) => _deck.PlaceOf(Device, Page, control, apps, _options.Current);

    /// <summary>What the keys show: an app's name, "-" for none, else the role.</summary>
    private string Shown(int keys, AudioApp[] apps) => string.Join(' ', Enumerable.Range(0, keys).Select(i => Place($"key.{i}", apps)).Select(static place => place.Role switch
    {
        SoundAppRole.App => place.App,
        SoundAppRole.Free => "-",
        _ => place.Role.ToString(),
    }));

    // ---------------------------------------------------------------- places

    [Test]
    public void PlaceOf_FewerAppsThanKeys_FillsTheFirstKeys()
    {
        // Arrange
        AppearKeys(3);

        // Act
        var shown = Shown(3, Apps("a", "b"));

        // Assert
        Assert.That(shown, Is.EqualTo("a b -"));
    }

    [Test]
    public void PlaceOf_TenKeysAndMore_FillsInReadingOrder()
    {
        // Arrange
        _deck.Appear(Device, Page, "key.10", string.Empty);
        _deck.Appear(Device, Page, "key.2", string.Empty);

        // Act
        var first = Place("key.2", Apps("a"));

        // Assert
        Assert.That(first.App, Is.EqualTo("a"));
    }

    [Test]
    public void PlaceOf_AnAppCloses_LeavesTheOthersInPlace()
    {
        // Arrange
        AppearKeys(3);
        Shown(3, Apps("a", "b", "c"));

        // Act
        var shown = Shown(3, Apps("b", "c"));

        // Assert
        Assert.That(shown, Is.EqualTo("- b c"));
    }

    [Test]
    public void PlaceOf_AClosedAppReturns_GetsItsKeyBack()
    {
        // Arrange
        AppearKeys(3);
        Shown(3, Apps("a", "b"));
        Shown(3, []);

        // Act
        var shown = Shown(3, Apps("b"));

        // Assert
        Assert.That(shown, Is.EqualTo("- b -"));
    }

    [Test]
    public void PlaceOf_APinnedApp_StaysOnItsKeyOnly()
    {
        // Arrange
        AppearKeys(2);
        _deck.Appear(Device, Page, "key.1", "b");

        // Act
        var open = Shown(2, Apps("a", "b"));
        var closed = Shown(2, Apps("a"));

        // Assert
        Assert.That((open, closed), Is.EqualTo(("a b", "a b")));
    }

    [Test]
    public void PlaceOf_AHiddenApp_GetsNoKey()
    {
        // Arrange
        AppearKeys(2);
        _options.Hide("a");

        // Act
        var shown = Shown(2, Apps("a", "b"));

        // Assert
        Assert.That(shown, Is.EqualTo("b -"));
    }

    [Test]
    public void ShowMore_MoreAppsThanKeys_ShowsTheNextOnesAndGoesAround()
    {
        // Arrange
        AppearKeys(3);
        var apps = Apps("a", "b", "c", "d", "e");
        var pages = new List<string> { Shown(3, apps) };

        // Act
        for (var i = 0; i < 3; i++)
        {
            _deck.ShowMore(Device, Page, "key.2", 1);
            pages.Add(Shown(3, apps));
        }

        // Assert
        Assert.That(pages, Is.EqualTo(new[] { "a b More", "c d More", "e - More", "a b More" }));
    }

    [Test]
    public void PlaceOf_TheAppsFitAgain_ShowsThemAll()
    {
        // Arrange
        AppearKeys(3);
        Shown(3, Apps("a", "b", "c", "d", "e"));
        _deck.ShowMore(Device, Page, "key.2", 1);

        // Act
        var shown = Shown(3, Apps("b", "e"));

        // Assert
        Assert.That(shown, Is.EqualTo("e b -"));
    }

    [Test]
    public void PlaceOf_KeysAndKnobs_EachHoldTheApps()
    {
        // Arrange
        AppearKeys(1);
        _deck.Appear(Device, Page, Knob, string.Empty);

        // Act
        var places = (Place(FirstKey, Apps("a")).App, Place(Knob, Apps("a")).App);

        // Assert
        Assert.That(places, Is.EqualTo(("a", "a")));
    }

    // ---------------------------------------------------------------- picking

    [TestCase(5, "key.1", "a b VolumeDown Mute VolumeUp")]
    [TestCase(5, "key.4", "a VolumeDown Mute VolumeUp e")]
    [TestCase(3, "key.0", "a VolumeDown VolumeUp")]
    [TestCase(2, "key.0", "a Mute")]
    [TestCase(1, "key.0", "a")]
    public void TogglePick_AnApp_TurnsTheKeysNextToItIntoVolumeKeys(int keys, string picked, string expected)
    {
        // Arrange
        AppearKeys(keys);
        var apps = Apps([.. new[] { "a", "b", "c", "d", "e" }.Take(keys)]);

        // Act
        _deck.TogglePick(Device, Page, picked, Place(picked, apps).App!);

        // Assert
        Assert.That(Shown(keys, apps), Is.EqualTo(expected));
    }

    [Test]
    public void TogglePick_ARowWithEnoughKeys_KeepsTheVolumeKeysInIt()
    {
        // Arrange
        const int Columns = 4;
        AppearKeys(2 * Columns);
        _deck.ControlsOf = static _ => [.. Enumerable.Range(0, 2 * Columns).Select(static i =>
            new PhysicalControl($"key.{i}", "Key", ControlType.Key, new Rect(i % Columns * 100, i / Columns * 100, 90, 90), InputCapabilities.Press, OutputCapabilities.ColorImage))];
        var apps = Apps("a", "b", "c", "d", "e", "f", "g", "h");

        // Act
        _deck.TogglePick(Device, Page, "key.2", "c");

        // Assert
        Assert.That(Shown(2 * Columns, apps), Is.EqualTo("VolumeDown Mute c VolumeUp e f g h"));
    }

    [Test]
    public void TogglePick_NearbyKeysTurnedOff_ChangesNoKey()
    {
        // Arrange
        AppearKeys(2);
        _options.Update(static options => options with { ControlsOnNearbyKeys = false });

        // Act
        _deck.TogglePick(Device, Page, FirstKey, "a");

        // Assert
        Assert.That(Shown(2, Apps("a", "b")), Is.EqualTo("a b"));
        Assert.That(Place(FirstKey, Apps("a", "b")).IsPicked, Is.True);
    }

    [Test]
    public void PlaceOf_NoInputForTheSetTime_LetsGoButKeepsTheFollowedApp()
    {
        // Arrange
        AppearKeys(2);
        _deck.TogglePick(Device, Page, FirstKey, "a");

        // Act
        _now = _options.Current.LetGoSeconds * 1000L;
        var shown = Shown(2, Apps("a", "b"));

        // Assert
        Assert.That((shown, _deck.FollowedApp(Device)), Is.EqualTo(("a b", "a")));
    }

    [Test]
    public void Disappear_ThePickedKey_LetsGo()
    {
        // Arrange
        AppearKeys(2);
        _deck.TogglePick(Device, Page, FirstKey, "a");

        // Act
        _deck.Disappear(Device, Page, FirstKey);
        _deck.Appear(Device, Page, FirstKey, string.Empty);

        // Assert
        Assert.That(Place(FirstKey, Apps("a")).IsPicked, Is.False);
    }

    // ---------------------------------------------------------------- the action

    private SoundAppAction Action(AudioApp[] apps, Action<string, double, bool>? changed = null, TimeSpan? hideDelay = null) => new(_deck, _options)
    {
        Apps = () => apps,
        HideDelay = hideDelay ?? System.Threading.Timeout.InfiniteTimeSpan,
        Change = (name, change) =>
        {
            var (level, muted) = change(AppVolume.Find(apps, name)!);
            changed?.Invoke(name, level, muted);
            return true;
        },
    };

    private static ActionContext Input(string control, InputCapabilities input, int value = 0, IActionHost? host = null) =>
        new(Device, control, new VariableStore(), input, value) { ProfileId = Page, Host = host ?? NullActionHost.Instance };

    [Test]
    public void Execute_ATapOnAnApp_PicksItOnRelease()
    {
        // Arrange
        AppearKeys(1);
        var apps = Apps("a");
        var action = Action(apps);

        // Act
        action.Execute(Input(FirstKey, InputCapabilities.Press));
        var whileDown = Place(FirstKey, apps).IsPicked;
        action.Execute(Input(FirstKey, InputCapabilities.Release));

        // Assert
        Assert.That((whileDown, Place(FirstKey, apps).IsPicked), Is.EqualTo((false, true)));
    }

    [Test]
    public void Execute_AReleaseWithoutAPress_PicksNothing()
    {
        // Arrange
        AppearKeys(1);
        var apps = Apps("a");

        // Act
        Action(apps).Execute(Input(FirstKey, InputCapabilities.Release));

        // Assert
        Assert.That(Place(FirstKey, apps).IsPicked, Is.False);
    }

    [Test]
    public async Task Execute_TheVolumeUpKey_TurnsThePickedAppUp()
    {
        // Arrange
        AppearKeys(4);
        var changed = new TaskCompletionSource<(string, double)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = Action(Apps("a", "b"), (app, level, _) => changed.SetResult((app, level)));
        _deck.TogglePick(Device, Page, FirstKey, "a");

        // Act
        action.Execute(Input("key.3", InputCapabilities.Press));

        // Assert
        Assert.That(await changed.Task.WaitAsync(Timeout), Is.EqualTo(("a", 0.55)));
    }

    [Test]
    public async Task Execute_AKnobPress_MutesItsApp()
    {
        // Arrange
        _deck.Appear(Device, Page, Knob, string.Empty);
        var changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act
        Action(Apps("a"), (_, _, muted) => changed.SetResult(muted)).Execute(Input(Knob, InputCapabilities.Press));

        // Assert
        Assert.That(await changed.Task.WaitAsync(Timeout), Is.True);
    }

    [Test]
    public async Task Execute_AKeyHeldDown_HidesItsApp()
    {
        // Arrange
        AppearKeys(1);
        var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _options.Changed += hidden.SetResult;

        // Act
        Action(Apps("a"), hideDelay: TimeSpan.Zero).Execute(Input(FirstKey, InputCapabilities.Press));
        await hidden.Task.WaitAsync(Timeout);

        // Assert
        Assert.That(_options.Current.IsHidden("A"), Is.True);
    }

    // ---------------------------------------------------------------- options

    [Test]
    public void Update_TheOptions_AreThereAfterARestart()
    {
        // Arrange
        _options.Hide("a");

        // Act
        var reloaded = new SoundAppOptionsStore(OptionsPath).Current;

        // Assert
        Assert.That(reloaded.Hidden, Is.EqualTo(new[] { "a" }));
    }

    [Test]
    public void ShowSoundApp_InTheSettings_BringsTheAppBack()
    {
        // Arrange
        _options.Hide("a");
        _options.Hide("b");
        var settings = new AppSettingsViewModel(null, null, null, _options);

        // Act
        settings.ShowSoundAppCommand.Execute("a");

        // Assert
        Assert.That(settings.HiddenSoundApps, Is.EqualTo(new[] { "b" }));
    }
}
