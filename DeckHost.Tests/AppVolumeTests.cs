using DeckHost.App.Platform;
using DeckHost.App.SystemPlugins;
using DeckHost.Contracts;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Interfaces;
using DeckHost.Contracts.Models;
using DeckHost.Core.Plugins;
using DeckHost.Core.Rendering;
using DeckHost.Core.State;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>Volume per app: reading pactl, finding and merging apps, what the App Volume action does and draws.</summary>
public sealed class AppVolumeTests
{
    private const string Chrome = "chrome";
    private const string ChromeName = "Google Chrome";
    private const string Spotify = "Spotify";
    private const int KeySize = 112;

    private const string SinkInputs = """
        Sink Input #42
        	Driver: protocol-native.c
        	Corked: no
        	Mute: no
        	Volume: front-left: 29491 /  45% / -20.81 dB,   front-right: 32768 /  50% / -18.06 dB
        	        balance 0.10
        	Properties:
        		application.name = "Google Chrome"
        		application.icon_name = "google-chrome"
        		media.name = "Mute: yes"
        		application.process.binary = "chrome"

        Sink Input #57
        	Mute: yes
        	Volume: mono: 98304 / 150% / 10.57 dB
        	Properties:
        		application.name = "Spotify"

        Sink Input #60
        	Mute: no
        	Volume: mono: 65536 / 100% / 0.00 dB
        	Properties:
        		media.name = "Loopback from Microphone"
        """;

    private static AudioApp App(double level = 0.5, bool muted = false, string id = Chrome, string name = ChromeName, string? icon = null) => new(id, name, level, muted, icon);

    private static ActionSettings Settings(params (string Key, string Value)[] values) =>
        new(values.Select(static pair => new KeyValuePair<string, string>(pair.Key, pair.Value)));

    // ---------------------------------------------------------------- pactl

    [Test]
    public void ParseSinkInputs_PactlOutput_ReadsEveryStreamOfAnApp()
    {
        // Act
        var streams = AppVolume.ParseSinkInputs(SinkInputs.ReplaceLineEndings("\n"));

        // Assert
        Assert.That(streams, Is.EqualTo(new[]
        {
            new AudioStream("42", Chrome, ChromeName, 0.45, false, "google-chrome"),
            new AudioStream("57", Spotify, Spotify, 1, true),
        }));
    }

    [Test]
    public void ParseSinkInputs_NothingPlays_IsEmpty()
    {
        // Act
        var streams = AppVolume.ParseSinkInputs(string.Empty);

        // Assert
        Assert.That(streams, Is.Empty);
    }

    // ---------------------------------------------------------------- apps

    [Test]
    public void Merge_SeveralStreamsOfAnApp_AreOneAppWithTheLoudestLevel()
    {
        // Arrange
        AudioStream[] streams = [new("1", Chrome, ChromeName, 0.2, true), new("2", "CHROME", ChromeName, 0.6, false)];

        // Act
        var apps = AppVolume.Merge(streams);

        // Assert
        Assert.That(apps, Is.EqualTo(new[] { App(0.6) }));
    }

    [TestCase("chrome")]
    [TestCase("Chrome.exe")]
    [TestCase(" google chrome ")]
    public void Find_TheProcessOrTheName_IsTheApp(string name)
    {
        // Act
        var app = AppVolume.Find([App(id: Spotify, name: Spotify), App()], name);

        // Assert
        Assert.That(app?.Id, Is.EqualTo(Chrome));
    }

    [TestCase("")]
    [TestCase(null)]
    [TestCase("chro")]
    public void Find_AnotherOrNoName_IsNull(string? name)
    {
        // Act
        var app = AppVolume.Find([App()], name);

        // Assert
        Assert.That(app, Is.Null);
    }

    [Test]
    public void Find_AProcessNameCutByLinux_IsTheApp()
    {
        // Arrange
        const string Full = "telegram-desktop";
        const string Cut = "telegram-deskto";

        // Act
        var app = AppVolume.Find([App(id: Full, name: "Telegram")], Cut);

        // Assert
        Assert.That(app?.Id, Is.EqualTo(Full));
    }

    [Test]
    public void Suggest_AppsWithSoundAndOpenApps_ListsEachOnce()
    {
        // Act
        var names = AppVolume.Suggest([App()], ["chrome", "notepad"]);

        // Assert
        Assert.That(names, Is.EqualTo(new[] { ChromeName, "notepad" }));
    }

    [Test]
    public void Suggest_TwoAppsWithTheSameName_ListsTheirProcesses()
    {
        // Act
        var names = AppVolume.Suggest([App(id: "game", name: "Game"), App(id: "game-beta", name: "Game")], []);

        // Assert
        Assert.That(names, Is.EqualTo(new[] { "game", "game-beta" }));
    }

    // ---------------------------------------------------------------- changes

    [TestCase(0.5, false, 5, 0.55, false)]
    [TestCase(0.98, false, 5, 1, false)]
    [TestCase(0.02, false, -5, 0, false)]
    [TestCase(0.5, true, 5, 0.55, false)]
    [TestCase(0.5, true, -5, 0.45, true)]
    public void Step_UpOrDown_StaysInRangeAndUnmutesOnlyGoingUp(double level, bool muted, int percent, double expectedLevel, bool expectedMuted)
    {
        // Act
        var (newLevel, newMuted) = AppVolume.Step(App(level, muted), percent);

        // Assert
        Assert.That(newLevel, Is.EqualTo(expectedLevel).Within(1e-9));
        Assert.That(newMuted, Is.EqualTo(expectedMuted));
    }

    [TestCase("mute", 0.5, true)]
    [TestCase("up", 0.6, false)]
    [TestCase("down", 0.4, false)]
    [TestCase("level", 0.3, false)]
    public void ChangeFor_APress_DoesWhatIsChosen(string press, double expectedLevel, bool expectedMuted)
    {
        // Arrange
        var settings = Settings((AppVolumeAction.PressKey, press), (AppVolumeAction.StepKey, "10"), (AppVolumeAction.LevelKey, "30"));

        // Act
        var (level, muted) = AppVolumeAction.ChangeFor(InputCapabilities.Press, 0, settings)!(App());

        // Assert
        Assert.That(level, Is.EqualTo(expectedLevel).Within(1e-9));
        Assert.That(muted, Is.EqualTo(expectedMuted));
    }

    [Test]
    public void ChangeFor_AFastTurnLeft_GoesDownByEveryClick()
    {
        // Arrange
        const int Clicks = -3;

        // Act
        var (level, _) = AppVolumeAction.ChangeFor(InputCapabilities.Rotate, Clicks, Settings((AppVolumeAction.StepKey, "10")))!(App());

        // Assert
        Assert.That(level, Is.EqualTo(0.2).Within(1e-9));
    }

    [TestCase(InputCapabilities.Release)]
    [TestCase(InputCapabilities.LongPress)]
    public void ChangeFor_OtherInputs_DoNothing(InputCapabilities input)
    {
        // Act
        var change = AppVolumeAction.ChangeFor(input, 0, ActionSettings.Empty);

        // Assert
        Assert.That(change, Is.Null);
    }

    // ---------------------------------------------------------------- the action

    [Test]
    public void OnAppear_CalledByTheHost_ReachesTheAction()
    {
        // Arrange
        var method = typeof(IDeckAction).GetMethod(nameof(IDeckAction.OnAppear))!;
        var map = typeof(AppVolumeAction).GetInterfaceMap(typeof(IDeckAction));

        // Act
        var target = map.TargetMethods[Array.IndexOf(map.InterfaceMethods, method)];

        // Assert
        Assert.That(target.DeclaringType, Is.EqualTo(typeof(AppVolumeAction)));
    }

    [Test]
    public void Draw_TheAppInFront_ShowsThatAppsVolume()
    {
        // Arrange
        var store = new VariableStore();
        store.Publish(VariableKeys.ForegroundApp, Chrome);
        var settings = Settings((AppVolumeAction.TargetKey, AppVolumeAction.FocusedApp));

        // Act
        using var loud = Render(KeySize, KeySize, settings, [App(1)], store);
        using var quiet = Render(KeySize, KeySize, settings, [App(0)], store);

        // Assert
        Assert.That(loud.Bytes, Is.Not.EqualTo(quiet.Bytes));
    }

    [Test]
    public void Draw_AnAppWithoutAnIcon_ShowsItsNameOnAKey()
    {
        // Act
        using var one = Render(KeySize, KeySize, Settings((AppVolumeAction.AppKey, "One")), [App(id: "One", name: "One")]);
        using var other = Render(KeySize, KeySize, Settings((AppVolumeAction.AppKey, "Two")), [App(id: "Two", name: "Two")]);

        // Assert
        Assert.That(one.Bytes, Is.Not.EqualTo(other.Bytes));
    }

    // ---------------------------------------------------------------- icons

    [Test]
    public void FindThemeIcon_AnIconInTheTheme_IsItsFile()
    {
        // Arrange
        using var data = new TemporaryFolder();
        var icon = data.Add("icons/hicolor/64x64/apps/spotify.png");

        // Act
        var found = AppIcons.FindThemeIcon([data.Path], "missing", "spotify");

        // Assert
        Assert.That(found, Is.EqualTo(icon));
    }

    [Test]
    public void FindThemeIcon_ANameThatIsAPath_IsRefused()
    {
        // Arrange
        using var data = new TemporaryFolder();
        data.Add("secret.png");

        // Act
        var found = AppIcons.FindThemeIcon([data.Path], "../secret");

        // Assert
        Assert.That(found, Is.Null);
    }

    // ---------------------------------------------------------------- Windows

    [Test]
    [Platform("Win")]
    public void Extract_AWindowsProgram_IsItsIconAsPng()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Arrange
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        // Act
        using var icon = SKBitmap.Decode(AppIcons.Extract(explorer));

        // Assert
        Assert.That(icon.Pixels.Count(static pixel => pixel.Alpha > 0), Is.GreaterThan(icon.Width));
    }

    [Test]
    [Platform("Win")]
    public void ProgramOf_ThisProcess_IsItsFile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Act
        var path = AppVolume.ProgramOf((uint)Environment.ProcessId);

        // Assert
        Assert.That(path, Is.EqualTo(Environment.ProcessPath).IgnoreCase);
    }

    [Test]
    public void Refresh_OnAnySystem_ReadsTheAppsOrNothing()
    {
        // Act and assert: a build machine may have no sound device, which must not throw.
        Assert.That(static () => AppVolume.Refresh(), Throws.Nothing);
    }

    private static SKBitmap Render(int width, int height, ActionSettings settings, IReadOnlyList<AudioApp> apps, VariableStore? store = null)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var resources = new SkiaDrawingResources();
        var context = new SkiaRenderContext(canvas, width, height, "dev", "key.0", store ?? new VariableStore(), resources, settings);
        new AppVolumeAction(new SoundAppDeck(), new SoundAppOptionsStore(Path.Combine(TestContext.CurrentContext.WorkDirectory, "no-sound-apps.json"))).Draw(context, apps);
        canvas.Flush();
        return bitmap;
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("deckhost-icons-").FullName;

        public string Add(string relative)
        {
            var file = System.IO.Path.Combine([Path, .. relative.Split('/')]);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, []);
            return file;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    // ---------------------------------------------------------------- the master volume

    private static readonly (double Level, bool Muted) MasterReading = (0.3, true);

    [Test]
    public void WithMaster_AppsAndTheSystemsSounds_ListsTheMasterFirstAndTheSoundsLast()
    {
        // Act
        var apps = AppVolume.WithMaster([App(id: AppVolume.AlertsId), App(id: "zoom")], MasterReading);

        // Assert
        Assert.That(apps.Select(static app => app.Id), Is.EqualTo(new[] { AppVolume.MasterId, "zoom", AppVolume.AlertsId }));
    }

    [Test]
    public void WithMaster_AReading_IsTheMastersLevelAndMute()
    {
        // Act
        var master = AppVolume.WithMaster([], MasterReading).Single();

        // Assert
        Assert.That((master.Level, master.Muted), Is.EqualTo(MasterReading));
    }

    [Test]
    public void WithMaster_NoPlaybackDevice_ListsOnlyTheApps()
    {
        // Act
        var apps = AppVolume.WithMaster([App(id: "zoom")], null);

        // Assert
        Assert.That(apps.Select(static app => app.Id), Is.EqualTo(new[] { "zoom" }));
    }

    [TestCase("wpctl", "wpctl set-volume @DEFAULT_AUDIO_SINK@ 30%; wpctl set-mute @DEFAULT_AUDIO_SINK@ 1")]
    [TestCase("pactl", "pactl set-sink-volume @DEFAULT_SINK@ 30%; pactl set-sink-mute @DEFAULT_SINK@ 1")]
    [TestCase("amixer", "amixer sset Master 30% mute")]
    public void SetCommands_ALinuxTool_SetsLevelAndMute(string tool, string expected)
    {
        // Act
        var commands = SystemVolume.SetCommands(tool, MasterReading.Level, MasterReading.Muted);

        // Assert
        Assert.That(string.Join("; ", commands.Select(static command => string.Join(' ', command))), Is.EqualTo(expected));
    }
}
