using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DeckHost.App.ViewModels;
using DeckHost.App.Views;
using DeckHost.Contracts.Enums;
using DeckHost.Contracts.Models;
using DeckHost.Core.Workflows;

namespace DeckHost.UiTests;

/// <summary>The search over the window (Ctrl+K): what it finds and what choosing a result does.</summary>
public sealed class SearchTests
{
    private const string Key = "key.0";
    private const string Knob = "encoder.0";
    private const string Mute = "system.mic-mute";
    private const string Next = "media.next";
    private const string Lock = "system.lock";
    private const string PageName = "Chat";
    private const string PageTitle = "Settings";

    private static void Select(TestEditor editor, string id) => editor.Main.SelectedControl = editor.Main.ControlItems.First(item => item.Id == id);

    private static SearchViewModel Search(TestEditor editor, string words) =>
        new(editor.Main, [new SearchPage(PageTitle, "Language and theme", string.Empty, static () => { })]) { Text = words };

    private static IEnumerable<string> ActionsOf(SearchViewModel search) => search.Results.Select(static result => result.Target).OfType<ActionItemViewModel>().Select(static action => action.Id);

    [TestCase("mic", "Microphone Mute", 0)]
    [TestCase("mute", "Microphone Mute", 1)]
    [TestCase("mute mic", "Microphone Mute", 1)]
    [TestCase("phone", "Microphone Mute", 2)]
    [TestCase("system", "Microphone Mute", 3)]
    [TestCase("talk", "Microphone Mute", 4)]
    [TestCase("mute banana", "Microphone Mute", null)]
    public void Rank_WordsInDifferentPlaces_CountTheNameMost(string words, string name, int? expected)
    {
        // Act
        var rank = SearchViewModel.Rank(words, (name, "System Controls", "Mutes, or push to talk"));

        // Assert
        Assert.That(rank, Is.EqualTo(expected));
    }

    [AvaloniaTest]
    public async Task Results_NothingTypedOnAKey_AreOftenUsedActions()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);

        // Act
        var search = Search(editor, string.Empty);

        // Assert
        Assert.That(ActionsOf(search).First(), Is.EqualTo(Mute));
        Assert.That(search.Results.Last().Kind, Is.EqualTo(SearchResultKind.AllActions));
    }

    [AvaloniaTest]
    public async Task Results_OnAKnob_OnlyHaveActionsForAKnob()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync(withKnobs: true);
        Select(editor, Knob);

        // Act
        var search = Search(editor, "volume");

        // Assert
        Assert.That(search.Results.Select(static result => result.Target).OfType<ActionItemViewModel>().Select(static action => action.IsCompatible), Is.Not.Empty.And.All.True);
        Assert.That(ActionsOf(search), Does.Contain("media.volume-knob"));
    }

    [AvaloniaTest]
    public async Task Results_NothingSelected_ShowTheActionInsteadOfPlacingIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.SelectedControl = null;

        // Act
        var search = Search(editor, "mute");

        // Assert
        Assert.That(search.Results[0].Kind, Is.EqualTo(SearchResultKind.FindAction));
    }

    [AvaloniaTest]
    public async Task Results_NamesOfPages_FindLayoutsAndDeckHostsOwn()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.AddPage();
        editor.Main.RenameLayout(editor.Main.SelectedProfile!, PageName, isPage: true);

        // Act
        var layout = Search(editor, PageName).Results.First(static result => result.Kind == SearchResultKind.Layout);
        var page = Search(editor, "language").Results.First(static result => result.Kind == SearchResultKind.Page);

        // Assert
        Assert.That((layout.Title, page.Title), Is.EqualTo((PageName, PageTitle)));
    }

    [AvaloniaTest]
    public async Task Results_WordsNothingFits_GoToAskDeckHostFirst()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);

        // Act
        var search = Search(editor, "make coffee tomorrow");

        // Assert
        Assert.That(search.Results.Select(static result => result.Kind), Is.EqualTo(new[] { SearchResultKind.Ask, SearchResultKind.Store, SearchResultKind.AllActions }));
        Assert.That(search.Current!.Kind, Is.EqualTo(SearchResultKind.Ask));
    }

    [AvaloniaTest]
    public async Task Move_UpFromTheFirst_GoesToTheLast()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var search = Search(editor, "mute");

        // Act
        search.Move(-1);

        // Assert
        Assert.That(search.Current, Is.SameAs(search.Results.Last()));
    }

    // ---------------------------------------------------------------- controls in use

    private const string SecondKey = "key.1";
    private const string Folder = "builtin.folder";
    private const string OwnText = "Go live";
    private const string WebRequest = "system.http";
    private const string Address = "https://example.com/hook";
    private const string Secret = "hunter2";

    private static void Put(TestEditor editor, string control, string actionId, string? text = null, params (string Key, string Value)[] settings)
    {
        var action = editor.Main.ListedActions.First(action => action.Id == actionId);
        var values = settings.Aggregate(action.DefaultSettings, static (all, setting) => all.With(setting.Key, setting.Value));
        editor.Main.ApplyBinding(control, new ControlBinding(control, ProfileActionKind.Single, action.ToActionReference(values), new ControlAppearance { Text = text }, []));
    }

    private static List<SearchResultViewModel> KeysOf(SearchViewModel search) => [.. search.Results.Where(static result => result.Kind == SearchResultKind.Key)];

    private static void PickDevice(TestEditor editor, string id) => editor.Main.PickedDevice = editor.Main.DeviceChoices.First(choice => choice.Id == id);

    [AvaloniaTest]
    [TestCase("go live")]
    [TestCase("microphone")]
    [TestCase("live chat")]
    public async Task Results_WordsOfAKeyOnAnotherPage_FindItAndSayWhereItIs(string words)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var first = editor.Main.SelectedProfile!;
        editor.Main.AddPage();
        editor.Main.RenameLayout(editor.Main.SelectedProfile!, PageName, isPage: true);
        Put(editor, SecondKey, Mute, OwnText);
        editor.Main.SelectedProfile = first;

        // Act
        var found = KeysOf(Search(editor, words));

        // Assert
        Assert.That(found.Select(static key => key.Title), Is.EqualTo(new[] { OwnText }));
        Assert.That(found[0].Details, Does.Contain("Key 2").And.Contain(PageName).And.Contain("Microphone Mute"));
    }

    [AvaloniaTest]
    public async Task Results_OnlyTheNameOfAPage_FindNoKeysOnIt()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        editor.Main.RenameLayout(editor.Main.SelectedProfile!, PageName, isPage: false);
        Put(editor, Key, Mute);

        // Act
        var search = Search(editor, PageName);

        // Assert
        Assert.That(KeysOf(search), Is.Empty);
        Assert.That(search.Results.Where(static result => result.Kind == SearchResultKind.Layout).Select(static result => result.Title), Is.EqualTo(new[] { PageName }));
    }

    [AvaloniaTest]
    public async Task Results_AnAddressInAKeysSettings_FindTheKeyAndShowTheAddress()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, WebRequest, OwnText, ("url", Address), ("headers", Secret));

        // Act
        var found = KeysOf(Search(editor, "example"));

        // Assert
        Assert.That(found.Single().Details, Does.EndWith(Address));
    }

    [AvaloniaTest]
    public async Task Results_ASecretInAKeysSettings_FindNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, Key, WebRequest, OwnText, ("url", Address), ("headers", Secret));

        // Act
        var found = KeysOf(Search(editor, Secret));

        // Assert
        Assert.That(found, Is.Empty);
    }

    [AvaloniaTest]
    public async Task Results_AKeyWhoseActionIsAStep_FindTheKey()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        Put(editor, Key, Mute);
        editor.Main.Editor!.RowOf(KeyRow.Hold).AddCommand.Execute(null);
        editor.Main.PlaceAction(editor.Main.SelectedControl!.Control, editor.Main.ListedActions.First(static action => action.Id == Lock).Action);
        editor.Main.StopPicking();

        // Act
        var found = KeysOf(Search(editor, "lock"));

        // Assert
        Assert.That(found.Select(static key => ((PlacedKey)key.Target!).Control.Id), Is.EqualTo(new[] { Key }));
    }

    [AvaloniaTest]
    public async Task Results_AKeyWhosePluginIsGone_FindTheKeyByItsAction()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        var gone = new ActionReference("gone.plugin", "Gone Plugin", "gone.scene", "Switch scene", InputCapabilities.Press, OutputCapabilities.None);
        editor.Main.SelectedProfile!.AddUnresolvedBinding(new ControlBinding(Key, ProfileActionKind.Single, gone, new ControlAppearance(), []));

        // Act
        var found = KeysOf(Search(editor, "scene"));

        // Assert
        Assert.That(found.Select(static key => key.Title), Is.EqualTo(new[] { "Switch scene" }));
    }

    [TestCase("mute me", SearchResultKind.Key)]
    [TestCase("mute", SearchResultKind.Action)]
    [AvaloniaTest]
    public async Task Current_OnAnEmptyKey_IsTheKeyOnlyWhenItsNameFitsBetterThanAnyAction(string words, SearchResultKind expected)
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Put(editor, SecondKey, Mute, "Mute me");
        Select(editor, Key);

        // Act
        var search = Search(editor, words);

        // Assert
        Assert.That(search.Current!.Kind, Is.EqualTo(expected));
    }

    [AvaloniaTest]
    public async Task Results_WhileAddingToARow_HaveNoKeys()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        Put(editor, Key, Mute);
        editor.Main.Editor!.RowOf(KeyRow.Hold).AddCommand.Execute(null);

        // Act
        var found = KeysOf(Search(editor, "mute"));

        // Assert
        Assert.That(found, Is.Empty);
    }

    // ---------------------------------------------------------------- in the window

    private static MainWindow Show(TestEditor editor)
    {
        var window = new MainWindow { DataContext = editor.Main, Width = 1300, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void Press(MainWindow window, PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static RawInputModifiers Command => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    [AvaloniaTest]
    public async Task CtrlK_TypeAndEnter_PutsTheActionOnTheSelectedKeyAndShowsSetup()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        var window = Show(editor);

        // Act
        Press(window, PhysicalKey.K, Command);
        window.KeyTextInput("next track");
        Dispatcher.UIThread.RunJobs();
        Press(window, PhysicalKey.Enter);

        // Assert
        Assert.That(editor.Main.SelectedProfile!.GetModel(Key)?.Action.ActionId, Is.EqualTo(Next));
        Assert.That((window.IsSearching, window.FindControl<RadioButton>("SetupTab")!.IsChecked), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task CtrlK_AKeyInAFolderOfAnotherDevice_GoesThereAndShowsItsSetup()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        PickDevice(editor, TestEditor.OtherDevice);
        Select(editor, Key);
        editor.Main.PlaceAction(editor.Main.SelectedControl!.Control, editor.Main.ListedActions.First(static action => action.Id == Folder).Action);
        var folder = editor.Main.AllLayouts.Single(static layout => layout.IsFolder);
        editor.Main.SelectedProfile = folder;
        Put(editor, SecondKey, Mute, OwnText);
        PickDevice(editor, TestEditor.EditedDevice);
        editor.Main.SelectedControl = null;
        var window = Show(editor);

        // Act
        Press(window, PhysicalKey.K, Command);
        window.KeyTextInput(OwnText);
        Dispatcher.UIThread.RunJobs();
        Press(window, PhysicalKey.Enter);

        // Assert
        Assert.That((editor.Main.SelectedDevice!.Id, editor.Main.SelectedProfile!.Id, editor.Main.SelectedControl?.Id), Is.EqualTo((TestEditor.OtherDevice, folder.Id, SecondKey)));
        Assert.That((window.IsSearching, window.FindControl<RadioButton>("SetupTab")!.IsChecked), Is.EqualTo((false, true)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task Esc_WhileSearching_ClosesItAndChangesNothing()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        var window = Show(editor);
        Press(window, PhysicalKey.K, Command);
        var opened = window.IsSearching;

        // Act
        Press(window, PhysicalKey.Escape);

        // Assert
        Assert.That((opened, window.IsSearching, editor.Main.SelectedControl!.Id), Is.EqualTo((true, false, Key)));
        window.Close();
    }

    [AvaloniaTest]
    public async Task AddUnderHold_ThenEnter_PutsTheActionInThatRow()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        editor.Main.PlaceAction(editor.Main.SelectedControl!.Control, editor.Main.ListedActions.First(static action => action.Id == Mute).Action);
        var window = Show(editor);
        var hold = editor.Main.Editor!.RowOf(KeyRow.Hold);

        // Act
        hold.AddCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        window.KeyTextInput("lock");
        Dispatcher.UIThread.RunJobs();
        Press(window, PhysicalKey.Enter);

        // Assert
        Assert.That(editor.Main.Editor!.RowOf(KeyRow.Hold).Steps.Select(static step => step.Action.Id), Is.EqualTo(new[] { Lock }));
        window.Close();
    }

    [AvaloniaTest]
    public async Task ShowAllActions_WhileAddingToARow_StillPicksForThatRow()
    {
        // Arrange
        await using var editor = await TestEditor.OpenAsync();
        Select(editor, Key);
        editor.Main.PlaceAction(editor.Main.SelectedControl!.Control, editor.Main.ListedActions.First(static action => action.Id == Mute).Action);
        var window = Show(editor);
        editor.Main.Editor!.RowOf(KeyRow.Hold).AddCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        // Act
        Press(window, PhysicalKey.ArrowUp);
        Press(window, PhysicalKey.Enter);

        // Assert
        Assert.That((window.IsSearching, editor.Main.IsPicking, window.FindControl<Control>("ActionsArea")!.IsVisible), Is.EqualTo((false, true, true)));
        window.Close();
    }
}
