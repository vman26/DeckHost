# Translate DeckHost

DeckHost comes in English, Dutch, German and French. You can improve those or add your own language. You don't
need to program or build anything: a language is one text file, and DeckHost shows it as soon as you put it in a folder.

The language is under **Settings → Look and language → Language**. DeckHost follows your system unless you pick one; a new choice shows right away, and your deck and plugins keep running.

## Add or improve a language

1. **Get the file.** The files are in
   [`DeckHost.App/Languages`](https://github.com/vman26/DeckHost/tree/develop/DeckHost.App/Languages).
    - To improve a language, download its file, such as `de.po`.
    - For a new language, download `deckhost.pot` and rename it to your language's code with `.po` at the end:
      `es.po` for Spanish, `pl.po` for Polish, `pt-BR.po` for Brazilian Portuguese.
2. **Translate.** [Poedit](https://poedit.net) is free and shows each English text with a box for yours. A new
   language's header needs its code after `Language:` and its plural rule after `Plural-Forms:`; Poedit fills in both
   when you choose **Create New Translation** and open `deckhost.pot`. Any text editor works too.
3. **Try it.** Put the file in DeckHost's `languages` folder (create it if it isn't there). Then open the settings and
   pick the language. Your file is used instead of the one that comes with DeckHost. After you change the file, pick
   another language and then yours again.

    | System | Folder |
    | --- | --- |
    | Windows | `%AppData%\DeckHost\languages` |
    | Linux | `~/.config/DeckHost/languages` |
    | macOS | `~/Library/Application Support/DeckHost/languages` |

4. **Share it.** Open a pull request that adds the file to `DeckHost.App/Languages`: on GitHub, open that folder and
   choose **Add file → Upload files**. Or attach the file to a
   [translation issue](https://github.com/vman26/DeckHost/issues/new?template=translation.yml), and we add it.

You don't have to finish it. A text without a translation shows in English, and the language list says how much is done.
Part of a language helps, and someone else can go on from there.

## What to look out for

- **Keep `{0}`, `{1}` and so on.** DeckHost fills in a name or number there. Put them where your language needs them;
  the notes above a text say what each one is. A translation that misses one isn't used.
- **Texts with two forms** ("1 key", "3 keys") have a box for each plural form of your language.
- **Leave names as they are**: DeckHost, Stream Deck, Web Deck, Multi Action, and the names of plugins and devices.
- **Buttons have little room.** Keep them short, and use the same word for the same thing everywhere.
- The words other programs use on your system are usually the right ones.

The Dutch, German and French texts were first written by an AI. If something sounds odd in your language, please change it.

## What isn't translated

- Plugins you install bring their own texts. DeckHost translates only its own, including its built-in actions.
- The log and the details in a problem report stay in English, so whoever helps you can read them.
- What you typed yourself, such as profile names, stays as you wrote it. A folder or profile DeckHost made in one
  language keeps its name when you switch.

## For developers

Write the English text in the code and wrap it, and it can be translated:

| Where | How |
| --- | --- |
| A text in a view (`.axaml`) | Nothing to do: `ViewTexts` translates literal texts |
| A text in code | `T("Save")`, or `T($"Saved {name}.")` with values |
| A number of things | `Plural(count, $"{count} key", $"{count} keys")` |
| A name or description an action, setting or node declares | Nothing to do: it's translated where it's shown |

`T` needs a text in the code itself, not a variable, or the tools can't find it. Put a whole sentence in one text:
languages order their words differently.

After adding or changing texts, update the files:

```
UPDATE_TRANSLATIONS=1 dotnet test DeckHost.Tests --filter TranslationTests
```

(PowerShell: `$env:UPDATE_TRANSLATIONS=1` first.) This rewrites `deckhost.pot` and gives every language the same list;
translations that still apply stay. Forgetting it breaks nothing: the tests only warn, and the new texts show in English.
