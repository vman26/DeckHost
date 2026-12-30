using DeckHost.App.Platform;
using DeckHost.App.SystemPlugins;
using DeckHost.App.ViewModels;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Profiles;
using DeckHost.Core.Rendering;
using DeckHost.Core.State;
using DeckHost.Contracts;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>The keys of App Volume with the apps that have sound: which app is on which key, picking one, its volume keys, hiding and pinning.</summary>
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

    private AppVolumeAction Action(AudioApp[] apps, Action<string, double, bool>? changed = null, TimeSpan? hideDelay = null) => new(_deck, _options)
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
        Input(control, input, FillsItself, value, host);

    private static ActionContext Input(string control, InputCapabilities input, ActionSettings settings, int value = 0, IActionHost? host = null) =>
        new(Device, control, new VariableStore(), input, value) { ProfileId = Page, Host = host ?? NullActionHost.Instance, Settings = settings };

    private static ActionSettings Settings(params (string Key, string Value)[] values) =>
        new(values.ToDictionary(static value => value.Key, static value => value.Value));

    private static readonly ActionSettings FillsItself = Settings((AppVolumeAction.TargetKey, AppVolumeAction.AnyApp));
    private static readonly ActionSettings ShowsKeys = Settings((AppVolumeAction.AppKey, "a"), (AppVolumeAction.PressKey, AppVolumeAction.PressVolumeKeys));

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

    [Test]
    public void OnAppear_AKeyThatShowsVolumeKeys_HasItsAppAndNoOtherKeyDoes()
    {
        // Arrange
        var action = Action(Apps("b", "a"));

        // Act
        action.OnAppear(Input(FirstKey, InputCapabilities.None, ShowsKeys));
        action.OnAppear(Input("key.1", InputCapabilities.None));

        // Assert
        Assert.That(Shown(2, Apps("b", "a")), Is.EqualTo("a b"));
    }

    [Test]
    public void Execute_ATapOnAKeyThatShowsVolumeKeys_PicksItsApp()
    {
        // Arrange
        var apps = Apps("b", "a");
        var action = Action(apps);
        action.OnAppear(Input(FirstKey, InputCapabilities.None, ShowsKeys));

        // Act
        action.Execute(Input(FirstKey, InputCapabilities.Press, ShowsKeys));
        action.Execute(Input(FirstKey, InputCapabilities.Release, ShowsKeys));

        // Assert
        Assert.That(_deck.FollowedApp(Device), Is.EqualTo("a"));
    }

    [Test]
    public async Task Execute_AKeyForOneAppThatMutes_MutesItAtOnceAndPicksNothing()
    {
        // Arrange
        var changed = new TaskCompletionSource<(string, bool)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = Action(Apps("a"), (app, _, muted) => changed.SetResult((app, muted)));

        // Act
        action.Execute(Input(FirstKey, InputCapabilities.Press, Settings((AppVolumeAction.AppKey, "a"))));

        // Assert
        Assert.That(await changed.Task.WaitAsync(Timeout), Is.EqualTo(("a", true)));
        Assert.That(_deck.FollowedApp(Device), Is.Empty);
    }

    // ---------------------------------------------------------------- keys made with Sound App, and choices

    private const int OldStep = 10;

    private static ControlBinding OldKey(string control, string app) => new(control, ProfileActionKind.Single,
        new ActionReference(SystemPluginSet.MediaPluginId, string.Empty, OldSoundApp.ActionId, string.Empty, InputCapabilities.None, OutputCapabilities.None)
        {
            Settings = app.Length == 0 ? null : Settings(("app", app)),
        }, new ControlAppearance("Mine"), []);

    [TestCase(FirstKey, "", "target=any")]
    [TestCase(FirstKey, "a", "app=a press=keys target=app")]
    [TestCase(Knob, "", "target=any")]
    [TestCase(Knob, "a", "app=a step=10 target=app")]
    public void Upgrade_ASoundAppControl_IsAppVolumeThatDoesTheSame(string control, string app, string expected)
    {
        // Act
        var upgraded = OldSoundApp.Upgrade(OldKey(control, app), OldStep);

        // Assert
        var settings = upgraded.Action.EffectiveSettings;
        string[] keys = [AppVolumeAction.AppKey, AppVolumeAction.PressKey, AppVolumeAction.StepKey, AppVolumeAction.TargetKey];
        Assert.That(string.Join(' ', keys.Where(key => settings.Get(key).Length > 0).Select(key => $"{key}={settings.Get(key)}")), Is.EqualTo(expected));
        Assert.That((upgraded.Action.ActionId, upgraded.Appearance.Text), Is.EqualTo((AppVolumeAction.ActionId, "Mine")));
    }

    [Test]
    public void Upgrade_AnyOtherAction_IsLeftAlone()
    {
        // Arrange
        var old = OldKey(FirstKey, string.Empty);
        var other = old with { Action = old.Action with { ActionId = AppVolumeAction.ActionId } };

        // Act and assert
        Assert.That(OldSoundApp.Upgrade(other, OldStep), Is.SameAs(other));
    }

    [TestCase(AppVolumeAction.ChosenApp, false, FirstKey, true)]
    [TestCase(AppVolumeAction.PickedApp, false, FirstKey, false)]
    [TestCase(AppVolumeAction.ChosenApp, true, FirstKey, false)]
    [TestCase(AppVolumeAction.ChosenApp, false, Knob, false)]
    public void OffersOption_VolumeKeys_OnlyOnAKeyForOneApp(string target, bool isStep, string control, bool offered)
    {
        // Arrange
        var settings = Settings((AppVolumeAction.TargetKey, target));

        // Act
        var result = Action([]).OffersOption(AppVolumeAction.PressKey, AppVolumeAction.PressVolumeKeys, settings, isStep, control);

        // Assert
        Assert.That(result, Is.EqualTo(offered));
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
        Assert.That(settings.HiddenSoundApps.Select(static app => app.Id), Is.EqualTo(new[] { "b" }));
    }

    [Test]
    public void HiddenSoundApps_TheSystemsSounds_AreListedByTheNameOnTheKey()
    {
        // Arrange
        _options.Hide(AppVolume.AlertsId);

        // Act
        var settings = new AppSettingsViewModel(null, null, null, _options);

        // Assert
        Assert.That(settings.HiddenSoundApps.Select(static app => app.Name), Is.EqualTo(new[] { "Alert sounds" }));
    }

    // ---------------------------------------------------------------- the look

    [TestCase(AppVolume.MasterId, true)]
    [TestCase(AppVolume.AlertsId, true)]
    [TestCase(AppName, false)]
    public void Render_NamesTurnedOff_StillNamesTheSystemsVolumes(string id, bool named)
    {
        // Arrange
        _options.Update(static options => options with { Parts = new SoundAppParts(Name: false) });
        _deck.Appear(Device, Page, FirstKey, string.Empty);
        AudioApp[] apps = [new(id, id, StartLevel, false, Icons.Speaker)];
        var action = new AppVolumeAction(_deck, _options) { Apps = () => apps };
        var picture = new SoundAppPicture(AppVolume.ShownName(id), Icons.Speaker, StartLevel);

        // Act
        var drawn = Draw(context => action.Render(context));

        // Assert
        Assert.That(drawn, Is.EqualTo(Draw(new SoundAppParts(Name: named), picture)));
    }

    private const int KeySize = 112;
    private const string AppName = "Spotify";

    private static byte[] Draw(SoundAppParts parts, SoundAppPicture app) => Draw(context => SoundAppLook.Draw(context, parts, app));

    private static byte[] Draw(Action<IRenderContext> draw)
    {
        using var bitmap = new SKBitmap(KeySize, KeySize);
        using var canvas = new SKCanvas(bitmap);
        using var resources = new SkiaDrawingResources();
        var context = new SkiaRenderContext(canvas, KeySize, KeySize, Device, FirstKey, new VariableStore(), resources, FillsItself, profileId: Page);
        context.Clear(0xFF000000);
        draw(context);
        return bitmap.Bytes;
    }

    private static SoundAppPicture Picture(double? level = StartLevel, bool muted = false, string? icon = Icons.Music) => new(AppName, icon, level, muted);

    private static readonly SoundAppParts NoParts = new(Icon: false, Name: false, Bar: false, Border: false, Percentage: false);

    [TestCase(nameof(SoundAppParts.Bar))]
    [TestCase(nameof(SoundAppParts.Border))]
    [TestCase(nameof(SoundAppParts.Percentage))]
    public void Draw_APartThatShowsTheVolume_ChangesWithIt(string part)
    {
        // Arrange
        const double Louder = 0.8;
        var parts = part switch
        {
            nameof(SoundAppParts.Bar) => NoParts with { Bar = true },
            nameof(SoundAppParts.Border) => NoParts with { Border = true },
            _ => NoParts with { Percentage = true },
        };

        // Act
        var before = Draw(parts, Picture());
        var after = Draw(parts, Picture(Louder));

        // Assert
        Assert.That(after, Is.Not.EqualTo(before));
    }

    [Test]
    public void Draw_NoPartWithTheVolume_StillTellsMutedApart()
    {
        // Act
        var on = Draw(NoParts, Picture());
        var muted = Draw(NoParts, Picture(muted: true));

        // Assert
        Assert.That(muted, Is.Not.EqualTo(on));
    }

    [Test]
    public void Draw_AnAppWithoutAnIcon_ShowsItsName()
    {
        // Act
        var iconOnly = Draw(NoParts with { Icon = true }, Picture(icon: null));
        var nothing = Draw(NoParts, Picture());

        // Assert
        Assert.That(iconOnly, Is.EqualTo(nothing).And.Some.GreaterThan((byte)0));
    }

    [TestCase(25, true, false)]
    [TestCase(75, true, true)]
    public void RingPath_APercentage_FillsClockwiseFromTheTop(int percent, bool rightSide, bool leftSide)
    {
        // Arrange: a border without round corners, so a quarter ends in the middle of the right side.
        const float Middle = 12;
        const float JustInside = 0.5f;
        const float NextTo = 2;
        const int Thickness = 12;

        // Act
        using var path = SKPath.ParseSvgPathData(SoundAppLook.RingPath(KeySize, KeySize, 0, Thickness, 0, percent));

        // Assert
        Assert.That(path.Contains((2 * Middle) - JustInside, Middle - NextTo), Is.EqualTo(rightSide), "right side");
        Assert.That(path.Contains(JustInside, Middle + NextTo), Is.EqualTo(leftSide), "left side");
        Assert.That(path.Contains(Middle - NextTo, JustInside), Is.False, "left of the start");
    }

    [TestCase("Spotify", "Spotify")]
    [TestCase("Google Chrome", "Google|Chrome")]
    [TestCase("Visual Studio Code", "Visual|Studio Code")]
    public void SplitName_WordsAndNoWords_GivesAtMostTwoLines(string name, string expected)
    {
        // Act
        var lines = SoundAppLook.SplitName(name);

        // Assert
        Assert.That(string.Join('|', lines), Is.EqualTo(expected));
    }

    [Test]
    public void Shown_AFileFromBeforeTheParts_ShowsTheStandardOnes()
    {
        // Arrange
        File.WriteAllText(OptionsPath, """{"ControlsOnNearbyKeys":true,"LetGoSeconds":10,"Step":5,"Hidden":null}""");

        // Act
        var shown = new SoundAppOptionsStore(OptionsPath).Current.Shown;

        // Assert
        Assert.That(shown, Is.EqualTo(new SoundAppParts()));
    }

    [Test]
    public void SoundParts_BorderTurnedOnInTheSettings_KeepsTheOtherParts()
    {
        // Arrange
        var settings = new AppSettingsViewModel(null, null, null, _options);

        // Act
        settings.SoundParts.Border = true;

        // Assert
        Assert.That(new SoundAppOptionsStore(OptionsPath).Current.Shown, Is.EqualTo(new SoundAppParts(Border: true)));
    }

    [Test]
    public void Draw_ThePercentageOnTheIcon_LeavesTheIconMoreRoom()
    {
        // Arrange
        var below = NoParts with { Icon = true, Percentage = true };

        // Act
        var plain = Draw(below, Picture());
        var over = Draw(below with { PercentageOnIcon = true }, Picture());

        // Assert
        Assert.That(LitRows(over), Is.GreaterThan(LitRows(plain)));

        static int LitRows(byte[] pixels) => pixels.Chunk(KeySize * 4).Count(static row => row.Where(static (_, i) => i % 4 != 3).Any(static value => value > 0));
    }

    [Test]
    public void Export_AProfileWithALookOfItsOwn_KeepsIt()
    {
        // Arrange
        var look = new SoundAppParts(Border: true, PercentageOnIcon: true);
        var profile = new DeviceProfile(Page, "Profile", Device, []) { SoundAppLook = look };
        var file = Path.Combine(_folder, "look.deckhostprofile");

        // Act
        ProfileBundle.Export([profile], file);
        var imported = ProfileBundle.Import(file, Device, _folder);

        // Assert
        Assert.That(imported[0].SoundAppLook, Is.EqualTo(look));
    }
}
