using System.Globalization;
using DeckHost.App.Localization;
using DeckHost.Core.Localization;

namespace DeckHost.Tests;

/// <summary>Reading translation files and picking the language. Nothing here changes the language of the test run, which other tests share.</summary>
public sealed class LocalizationTests : IDisposable
{
    private const string Source = "Removed {0}.";
    private const string Translated = "{0} entfernt.";
    private const string PolishRule = "nplurals=3; plural=(n==1 ? 0 : n%10>=2 && n%10<=4 && (n%100<10 || n%100>=20) ? 1 : 2);";

    private readonly string _folder = Directory.CreateTempSubdirectory("deckhost-languages").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static PoFile FileWith(params PoEntry[] entries)
    {
        var file = new PoFile();
        file.Entries.AddRange(entries);
        return file;
    }

    [Test]
    public void Parse_TextOverSeveralLines_JoinsItAndReadsEscapes()
    {
        // Arrange
        const string Text = "msgid \"\"\n\"One \\\"two\\\"\\n\"\n\"three\"\nmsgstr \"Drei\"\n";

        // Act
        var entry = Expect.Single(PoFile.Parse(Text).Entries);

        // Assert
        Assert.That(entry.Source, Is.EqualTo("One \"two\"\nthree"));
    }

    [Test]
    public void Parse_FuzzyEntry_IsNotTranslated()
    {
        // Act
        var entry = Expect.Single(PoFile.Parse("#, fuzzy\nmsgid \"Save\"\nmsgstr \"Speichern?\"\n").Entries);

        // Assert
        Assert.That(entry.IsTranslated, Is.False);
    }

    [Test]
    public void Parse_LineThatIsNotPo_NamesTheLine() =>
        Assert.That(static () => PoFile.Parse("msgid \"Save\"\noops\n"), Throws.TypeOf<FormatException>().With.Message.Contains("2"));

    [TestCase(1, 0)]
    [TestCase(3, 1)]
    [TestCase(5, 2)]
    [TestCase(12, 2)]
    [TestCase(22, 1)]
    public void FormOf_RuleWithThreeForms_FollowsIt(long count, int expected) =>
        Assert.That(PluralRule.Parse(PolishRule).FormOf(count), Is.EqualTo(expected));

    [Test]
    public void Find_TranslationWithTheSamePlaceholders_ReturnsIt()
    {
        // Arrange
        var translation = new Translation("de", FileWith(new PoEntry(Source, null, [Translated])));

        // Act & Assert
        Assert.That(translation.Find(Source), Is.EqualTo(Translated));
    }

    [TestCase("Entfernt.")]
    [TestCase("{1} entfernt.")]
    [TestCase("{0 entfernt.")]
    public void Find_TranslationWithOtherPlaceholders_LeavesTheTextInEnglish(string broken)
    {
        // Arrange
        var translation = new Translation("de", FileWith(new PoEntry(Source, null, [broken])));

        // Act & Assert
        Assert.That(translation.Find(Source), Is.Null);
    }

    [Test]
    public void IsResult_TranslationThatIsAlsoAnEnglishText_KnowsItsOwn()
    {
        // Arrange: "Profiles" is "Profile" in German, which must not become "Profil" when it is looked up once more.
        const string AlsoEnglish = "Profile";
        var translation = new Translation("de", PoFile.Parse("msgid \"Profiles\"\nmsgstr \"Profile\"\n\nmsgid \"Profile\"\nmsgstr \"Profil\"\n"));

        // Act
        var result = translation.Find("Profiles")!;

        // Assert
        Assert.That((translation.IsResult(result), translation.IsResult(AlsoEnglish)), Is.EqualTo((true, false)));
    }

    [TestCase("system", "de-AT", "de")]
    [TestCase("system", "pt-BR", "pt-BR")]
    [TestCase("system", "ja-JP", "en")]
    [TestCase("system", "en-GB", "en")]
    [TestCase(null, "nl-NL", "nl")]
    [TestCase("fr", "de-DE", "fr")]
    [TestCase("en", "de-DE", "en")]
    [TestCase("gone", "de-DE", "en")]
    public void Resolve_SettingAndSystem_PicksTheLanguage(string? setting, string system, string expected) =>
        Assert.That(Languages.Resolve(setting, CultureInfo.GetCultureInfo(system), ["de", "nl", "fr", "pt-BR"]), Is.EqualTo(expected));

    [Test]
    public void Load_FileInTheUsersFolder_WinsOverTheBuiltInOne()
    {
        // Arrange
        const string Mine = "Mein Speichern";
        File.WriteAllText(Path.Combine(_folder, "de.po"), $"msgid \"Save\"\nmsgstr \"{Mine}\"\n");

        // Act
        var translation = Languages.Load("de", _folder);

        // Assert
        Assert.That(translation?.Find("Save"), Is.EqualTo(Mine));
    }

    [Test]
    public void All_HalfTranslatedFileOfANewLanguage_IsListedWithItsShare()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_folder, "sv.po"), "msgid \"Save\"\nmsgstr \"Spara\"\n\nmsgid \"Open\"\nmsgstr \"\"\n");

        // Act
        var swedish = Languages.All(_folder).Single(static language => language.Code == "sv");

        // Assert
        Assert.That(swedish.Name, Does.Contain("50"));
    }

    [Test]
    public void Load_FileThatCannotBeRead_LeavesDeckHostInEnglish()
    {
        // Arrange
        File.WriteAllText(Path.Combine(_folder, "sv.po"), "not a po file");

        // Act & Assert
        Assert.That(Languages.Load("sv", _folder), Is.Null);
    }
}
