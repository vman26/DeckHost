using System.Runtime.CompilerServices;
using DeckHost.App.Localization;
using DeckHost.Core.Localization;

namespace DeckHost.Tests;

/// <summary>
/// The translation files (<c>DeckHost.App/Languages</c>, docs/translating.md). After texts changed:
/// <c>UPDATE_TRANSLATIONS=1 dotnet test DeckHost.Tests --filter TranslationTests</c> updates the template and
/// every language's list of texts. Until then a new text shows in English, so the test only warns.
/// </summary>
public class TranslationTests
{
    private const string TemplateName = "deckhost.pot";

    private static string LanguagesDirectory([CallerFilePath] string path = "") =>
        Path.Combine(Path.GetDirectoryName(path)!, "..", "DeckHost.App", "Languages");

    private static IEnumerable<string> LanguageFiles() =>
        Directory.EnumerateFiles(LanguagesDirectory(), "*.po").Select(static path => Path.GetFileName(path)).Order(StringComparer.Ordinal);

    [Test]
    public void Template_TheTextsInTheCode_AreAllListed()
    {
        // Arrange
        var texts = TranslationTexts.Collect(Path.GetFullPath(Path.Combine(LanguagesDirectory(), "..", "..")));
        var templatePath = Path.Combine(LanguagesDirectory(), TemplateName);

        // Act
        if (Environment.GetEnvironmentVariable("UPDATE_TRANSLATIONS") == "1")
        {
            Update(texts.Entries, templatePath);
        }

        var listed = PoFile.Parse(File.ReadAllText(templatePath)).Entries.Select(static entry => entry.Source).ToHashSet(StringComparer.Ordinal);
        var missing = texts.Entries.Select(static entry => entry.Source).Where(source => !listed.Contains(source)).ToList();

        // Assert
        Assert.That(texts.Problems, Is.Empty, "T(…) needs a literal or interpolated text; in a sum with a value in it every part needs its $.");
        if (missing.Count > 0)
        {
            Assert.Warn($"{missing.Count} texts can't be translated yet. Run the tests once with UPDATE_TRANSLATIONS=1:\n" + string.Join('\n', missing));
        }
    }

    /// <summary>A text in a static field stays in the language it was first read in: use a property, or <see cref="PerLanguage{T}"/>.</summary>
    [Test]
    public void StaticFields_WithTexts_AreMadePerLanguage()
    {
        // Arrange
        var root = Path.GetFullPath(Path.Combine(LanguagesDirectory(), "..", ".."));

        // Act
        var kept = TranslationTexts.KeptInStaticFields(root);

        // Assert
        Assert.That(kept, Is.Empty);
    }

    [TestCaseSource(nameof(LanguageFiles))]
    public void LanguageFile_ItsTranslations_KeepThePlaceholders(string name)
    {
        // Arrange
        var file = PoFile.Parse(File.ReadAllText(Path.Combine(LanguagesDirectory(), name)));

        // Act
        var problems = file.Entries.Select(static entry => (entry.Source, Problem: Translation.FindProblem(entry))).Where(static entry => entry.Problem is not null).ToList();

        // Assert
        Assert.That(problems, Is.Empty);
    }

    [TestCaseSource(nameof(LanguageFiles))]
    public void LanguageFile_ItsPluralForms_MatchItsRule(string name)
    {
        // Arrange
        var file = PoFile.Parse(File.ReadAllText(Path.Combine(LanguagesDirectory(), name)));
        var forms = PluralRule.Parse(file.HeaderValue("Plural-Forms")).Forms;

        // Act
        var wrong = file.Entries.Where(entry => entry.Plural is not null && entry.Translations.Count != forms).Select(static entry => entry.Source);

        // Assert
        Assert.That(wrong, Is.Empty);
    }

    [TestCaseSource(nameof(LanguageFiles))]
    public void LanguageFile_WrittenAgain_StaysTheSame(string name)
    {
        // Arrange
        var text = File.ReadAllText(Path.Combine(LanguagesDirectory(), name)).ReplaceLineEndings("\n");

        // Act
        var written = PoFile.Parse(text).ToString();

        // Assert
        Assert.That(PoFile.Parse(written).ToString(), Is.EqualTo(written));
    }

    [Test]
    public void BuiltInCodes_TheLanguagesFolder_IsAllInTheApp()
    {
        // Act
        var codes = Languages.BuiltInCodes();

        // Assert
        Assert.That(codes, Is.EquivalentTo(LanguageFiles().Select(static name => Path.GetFileNameWithoutExtension(name))));
    }

    /// <summary>Writes the template, and brings every language's file to the same texts; its translations stay.</summary>
    private static void Update(IReadOnlyList<PoEntry> entries, string templatePath)
    {
        var template = new PoFile();
        template.HeaderComments.Add("The texts of DeckHost. To add a language, copy this file to <code>.po (docs/translating.md).");
        template.Header.Add(new("Project-Id-Version", "DeckHost"));
        template.Header.Add(new("Language", string.Empty));
        template.Header.Add(new("Content-Type", "text/plain; charset=UTF-8"));
        template.Header.Add(new("Content-Transfer-Encoding", "8bit"));
        template.Header.Add(new("Plural-Forms", "nplurals=2; plural=(n != 1);"));
        template.Entries.AddRange(entries.Select(static entry => entry with { Translations = Empty(entry.Plural is null ? 1 : 2) }));
        File.WriteAllText(templatePath, template.ToString());

        foreach (var name in LanguageFiles())
        {
            var path = Path.Combine(LanguagesDirectory(), name);
            var file = PoFile.Parse(File.ReadAllText(path));
            var forms = PluralRule.Parse(file.HeaderValue("Plural-Forms")).Forms;
            var translated = file.Entries.DistinctBy(static entry => entry.Source).ToDictionary(static entry => entry.Source, StringComparer.Ordinal);
            file.Entries.Clear();
            file.Entries.AddRange(entries.Select(entry =>
            {
                var expected = entry.Plural is null ? 1 : forms;
                return translated.TryGetValue(entry.Source, out var old)
                    ? entry with { Translations = old.Translations.Count == expected ? old.Translations : Empty(expected), Comments = old.Comments, IsFuzzy = old.IsFuzzy }
                    : entry with { Translations = Empty(expected) };
            }));
            File.WriteAllText(path, file.ToString());
        }
    }

    private static string[] Empty(int count) => [.. Enumerable.Repeat(string.Empty, count)];
}
