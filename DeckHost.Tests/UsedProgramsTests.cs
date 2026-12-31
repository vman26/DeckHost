using System.Buffers.Binary;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using DeckHost.App.Platform;
using SkiaSharp;

namespace DeckHost.Tests;

/// <summary>Finding the programs somebody uses most, for the welcome guide.</summary>
public sealed class UsedProgramsTests
{
    private const string Browser = "Browser";
    private const string Editor = "Editor";
    private const string Chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static ProgramUse Use(string name, int runs = 0, int daysAgo = 0, bool pinned = false, bool running = false) =>
        new(new UsedProgram(name, "/programs/" + name), runs, runs > 0 ? Now.AddDays(-daysAgo) : null, pinned, running);

    private static IEnumerable<string> RankNames(params ProgramUse[] uses) => UsedPrograms.Rank(uses, Now).Select(static program => program.Name);

    // ---------------------------------------------------------------- which ones

    [Test]
    public void Rank_SeveralPrograms_MostUsedFirst()
    {
        // Arrange and act
        var names = RankNames(Use(Editor, runs: 20), Use(Browser, runs: 50));

        // Assert
        Assert.That(names, Is.EqualTo(new[] { Browser, Editor }));
    }

    [Test]
    public void Rank_NotUsedForMonths_ComesAfterWhatIsUsedNow()
    {
        // Arrange and act
        var names = RankNames(Use("Old", runs: 100, daysAgo: 200), Use(Editor, runs: 20));

        // Assert
        Assert.That(names, Is.EqualTo(new[] { Editor, "Old" }));
    }

    [Test]
    public void Rank_PinnedButNeverUsed_IsLeftOut()
    {
        // Arrange and act
        var names = RankNames(Use("Came with it", pinned: true), Use(Editor, runs: 1));

        // Assert
        Assert.That(names, Is.EqualTo(new[] { Editor }));
    }

    [Test]
    public void Rank_SystemKeepsNoCounts_OffersWhatIsPinnedOrOpen()
    {
        // Arrange and act
        var names = RankNames(Use("Neither"), Use("Open", running: true), Use("Pinned", pinned: true));

        // Assert
        Assert.That(names, Is.EqualTo(new[] { "Pinned", "Open" }));
    }

    [Test]
    public void Rank_DeckHostItself_IsLeftOut()
    {
        // Arrange and act
        var names = RankNames(Use("DeckHost", runs: 99), Use(Editor, runs: 1));

        // Assert
        Assert.That(names, Is.EqualTo(new[] { Editor }));
    }

    [Test]
    public void Find_OnThisComputer_DoesNotFail()
    {
        // Act and assert
        Assert.That(UsedPrograms.Find(), Has.Count.LessThanOrEqualTo(UsedPrograms.MaxFound));
    }

    [Test]
    public void FileNameFor_NameWithASlash_StaysInTheFolder()
    {
        // Act
        var name = UsedPrograms.FileNameFor("../a:b");

        // Assert
        Assert.That(name, Is.EqualTo("___a_b"));
    }

    // ---------------------------------------------------------------- Linux

    [Test]
    [TestCase("/usr/bin/firefox %u", "/usr/bin/firefox", "")]
    [TestCase("\"/opt/My App/app\" --new %F", "/opt/My App/app", "--new")]
    [TestCase("env A=\"b c\" app", "env", "\"A=b c\" app")]
    [TestCase("flatpak run --file-forwarding com.spotify.Client @@u %U @@", "flatpak", "run --file-forwarding com.spotify.Client")]
    public void SplitExec_ALine_IsTheProgramAndItsArguments(string exec, string program, string arguments)
    {
        // Act
        var split = UsedPrograms.SplitExec(exec);

        // Assert
        Assert.That(split, Is.EqualTo((program, arguments)));
    }

    [Test]
    public void ParseDesktopFile_WithActions_ReadsOnlyTheProgram()
    {
        // Arrange
        const string file = "[Desktop Entry]\nType=Application\nName=Files\nName[nl]=Bestanden\nExec=nautilus %U\nIcon=org.gnome.Nautilus\n[Desktop Action new]\nName=New window\nExec=nautilus -w";

        // Act
        var entry = UsedPrograms.ParseDesktopFile(file, "nl");

        // Assert
        Assert.That(entry, Is.EqualTo(new UsedPrograms.DesktopEntry("Bestanden", "nautilus %U", "org.gnome.Nautilus")));
    }

    [Test]
    [TestCase("NoDisplay=true")]
    [TestCase("Hidden=true")]
    [TestCase("Terminal=true")]
    public void ParseDesktopFile_NotForAKey_IsNull(string line)
    {
        // Act
        var entry = UsedPrograms.ParseDesktopFile($"[Desktop Entry]\nType=Application\nName=Tool\nExec=tool\n{line}", "en");

        // Assert
        Assert.That(entry, Is.Null);
    }

    [Test]
    public void ParseGnomeUse_Scores_AreAShareOfTheHighest()
    {
        // Arrange
        const string xml = """<application-state><context id=""><application id="a.desktop" score="4000" last-seen="1700000000"/><application id="b.desktop" score="1000" last-seen="1700000000"/></context></application-state>""";

        // Act
        var use = UsedPrograms.ParseGnomeUse(xml);

        // Assert
        Assert.That(use.Select(static app => (app.Id, app.Runs)), Is.EqualTo(new[] { ("a.desktop", 100), ("b.desktop", 25) }));
    }

    [Test]
    public void ParseKdeLaunchers_TheTaskBar_IsItsApps()
    {
        // Act
        var pinned = UsedPrograms.ParseKdeLaunchers("[x]\nlaunchers=applications:firefox.desktop,preferred://filemanager,applications:org.kde.kate.desktop\n");

        // Assert
        Assert.That(pinned, Is.EqualTo(new[] { "firefox.desktop", "org.kde.kate.desktop" }));
    }

    [Test]
    public void ParseFavorites_GnomesDash_IsItsApps()
    {
        // Act
        var pinned = UsedPrograms.ParseFavorites("['firefox.desktop', 'org.gnome.Nautilus.desktop']\n");

        // Assert
        Assert.That(pinned, Is.EqualTo(new[] { "firefox.desktop", "org.gnome.Nautilus.desktop" }));
    }

    // ---------------------------------------------------------------- macOS

    [Test]
    public void ParseSpotlight_SeveralApps_KeepsThemApart()
    {
        // Arrange
        const string output = """
            kMDItemFSName       = "Safari.app"
            kMDItemLastUsedDate = 2026-12-30 10:11:12 +0000
            kMDItemUseCount     = 42
            kMDItemFSName       = "Chess.app"
            kMDItemLastUsedDate = (null)
            kMDItemUseCount     = (null)
            """;

        // Act
        var use = UsedPrograms.ParseSpotlight(output);

        // Assert
        Assert.That(use["Safari.app"], Is.EqualTo((42, (DateTimeOffset?)new DateTimeOffset(2026, 12, 30, 10, 11, 12, TimeSpan.Zero))));
        Assert.That(use["Chess.app"], Is.EqualTo((0, (DateTimeOffset?)null)));
    }

    [Test]
    public void ParseDock_AppsAndFolders_IsOnlyTheApps()
    {
        // Arrange
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0"><dict>
            <key>persistent-apps</key><array><dict><key>tile-data</key><dict><key>file-data</key><dict><key>_CFURLString</key><string>file:///Applications/Visual%20Studio%20Code.app/</string></dict></dict></dict></array>
            <key>persistent-others</key><array><dict><key>_CFURLString</key><string>file:///Applications/Other.app/</string></dict></array>
            </dict></plist>
            """;

        // Act
        var apps = UsedPrograms.ParseDock(xml);

        // Assert
        Assert.That(apps, Is.EqualTo(new[] { "/Applications/Visual Studio Code.app" }));
    }

    [Test]
    [Platform("MacOsX")]
    public void ParseSpotlight_WhatThisMacPrints_NamesTheApp()
    {
        // Act
        var use = UsedPrograms.ParseSpotlight(ExternalTool.Run("mdls", ["-name", "kMDItemFSName", "-name", "kMDItemUseCount", "-name", "kMDItemLastUsedDate", "/System/Applications/Calculator.app", "/System/Applications/Chess.app"]));

        // Assert: a build machine without an index says "(null)" for every name.
        Assert.That(use.Keys, Is.Empty.Or.EquivalentTo(new[] { "Calculator.app", "Chess.app" }));
    }

    // ---------------------------------------------------------------- Windows

    private static byte[] CountValue(int runs, DateTimeOffset lastUsed)
    {
        var value = new byte[72];
        BinaryPrimitives.WriteInt32LittleEndian(value.AsSpan(4), runs);
        BinaryPrimitives.WriteInt64LittleEndian(value.AsSpan(60), lastUsed.ToFileTime());
        return value;
    }

    [Test]
    public void ReadCount_AProgramInAKnownFolder_IsItsWholePath()
    {
        // Arrange
        const string written = @"{6Q809377-6NS0-444O-8957-N3773S02200R}\Abgrcnq++\abgrcnq++.rkr";

        // Act
        var count = UsedPrograms.ReadCount(written, CountValue(7, Now), static _ => @"C:\Program Files");

        // Assert
        Assert.That(count, Is.EqualTo(new UsedPrograms.WindowsCount(@"C:\Program Files\Notepad++\notepad++.exe", 7, Now)));
    }

    [Test]
    public void ReadCount_AnOlderShortValue_IsNull()
    {
        // Act
        var count = UsedPrograms.ReadCount("HRZR_PGYFRFFVBA", new byte[8], static _ => null);

        // Assert
        Assert.That(count, Is.Null);
    }

    [Test]
    public void CombineUse_ShortcutAndProgramCounted_TakesTheHighestOnce()
    {
        // Arrange
        (bool, UsedProgram)[] programs = [(false, new("Google Chrome", Chrome)), (true, new("Google Chrome", Chrome))];
        UsedPrograms.WindowsCount[] counts = [new(Chrome, 12, Now.AddDays(-1)), new(@"C:\Start\Google Chrome.lnk", 9, Now)];

        // Act
        var use = UsedPrograms.CombineUse(programs, counts, static _ => null).Single();

        // Assert
        Assert.That((use.Runs, use.LastUsed, use.IsPinned), Is.EqualTo((12, (DateTimeOffset?)Now, true)));
    }

    [Test]
    public void CombineUse_AnInstallerAndAStoreApp_OffersOnlyTheApp()
    {
        // Arrange
        const string terminal = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";
        UsedPrograms.WindowsCount[] counts = [new(@"C:\Users\me\Downloads\setup.exe", 3, Now), new(terminal, 5, Now)];

        // Act
        var uses = UsedPrograms.CombineUse([], counts, static id => new UsedProgram("Terminal", UsedPrograms.StoreAppPrefix + id));

        // Assert
        Assert.That(uses.Select(static use => (use.Program.Name, use.Runs)), Is.EqualTo(new[] { ("Terminal", 5) }));
    }

    [Test]
    [TestCase(Chrome, "", Chrome)]
    [TestCase(Chrome, "--profile=2", "a.lnk")]
    [TestCase("", "", "a.lnk")]
    [TestCase(@"C:\App\manual.pdf", "", null)]
    public void PickTarget_AShortcut_IsWhatLaunchAppStarts(string target, string arguments, string? expected)
    {
        // Act
        var picked = UsedPrograms.PickTarget("a.lnk", target, arguments, static _ => true);

        // Assert
        Assert.That(picked, Is.EqualTo(expected));
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void ProgramOfLink_ARealShortcut_IsItsProgram()
    {
        // Arrange
        var link = Path.Combine(Path.GetTempPath(), $"deckhost-{Guid.NewGuid():N}.lnk");
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        UsedPrograms.OnShellThread<object>(() =>
        {
            var shortcut = (UsedPrograms.IShellLinkW)new UsedPrograms.ShellLink();
            shortcut.SetPath(explorer);
            ((IPersistFile)shortcut).Save(link, true);
            return null;
        });

        // Act
        var program = UsedPrograms.OnShellThread(() => UsedPrograms.ProgramOfLink(link));
        File.Delete(link);

        // Assert
        Assert.That(program, Is.EqualTo(explorer).IgnoreCase);
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void StoreApp_WindowsSettings_HasANameAndAnIcon()
    {
        // Arrange
        const string settings = "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel";

        // Act
        var app = UsedPrograms.OnShellThread(static () => UsedPrograms.StoreApp(settings));
        var icon = UsedPrograms.OnShellThread(static () => UsedPrograms.ShellIcon(UsedPrograms.StoreAppPrefix + settings));

        // Assert
        Assert.That(app?.Name, Is.Not.Empty.And.Not.Null);
        using var picture = SKBitmap.Decode(icon);
        Assert.That(picture.Pixels.Any(static pixel => pixel.Alpha > 0), Is.True);
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void StoreApp_AnIdThatIsNotThere_IsNull()
    {
        // Act
        var app = UsedPrograms.OnShellThread(static () => UsedPrograms.StoreApp("Nobody.Nothing_0000000000000!App"));

        // Assert
        Assert.That(app, Is.Null);
    }
}
