namespace DeckHost.Core.Localization;

/// <summary>
/// Something with texts in it that is shared by the whole program (a static list of choices): made once per language, so it
/// follows when the user picks another one. A static field that calls <see cref="Translator.T(string?)"/> itself keeps the
/// language it was first read in; <c>TranslationTests</c> refuses those.
/// </summary>
public sealed class PerLanguage<T>(Func<T> make)
    where T : class
{
    private Made? _made;

    public T Value
    {
        get
        {
            var language = Translator.Current;
            if (_made is not { } made || !ReferenceEquals(made.Language, language))
            {
                _made = made = new Made(language, make());
            }

            return made.Value;
        }
    }

    private sealed record Made(Translation? Language, T Value);
}
