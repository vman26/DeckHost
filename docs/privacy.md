# Privacy

DeckHost has no account, no analytics and no telemetry. It only goes online for these:

| What | Where it connects | When |
|---|---|---|
| Update check | `api.github.com` (DeckHost's releases on GitHub) | Now and then, unless turned off in DeckHost settings |
| Downloading an update | `github.com` | When you choose to update |
| The plugin store | The store sources (DeckHost catalogs, OpenAction, the Elgato community archive and its mirror on `vman26.github.io` and `github.com`), `raw.githubusercontent.com` for READMEs, icon hosts | When you open the store |
| Node.js for plugins | `nodejs.org` | When a plugin runs on Node.js and you have no version 20 or newer, or you choose to try an older one for a plugin; after that, a look for a newer version at most every two weeks, when such a plugin starts |
| Icon search | `api.iconify.design` | When you search for icons |
| Plugins | Wherever a plugin connects | Plugins run on their own; DeckHost doesn't see or limit their traffic |
| Web Deck | Nothing outside your network; phones connect to DeckHost | When you turn sharing on |
| Ask DeckHost, with an AI service | The service you choose: Anthropic, DeepSeek, Google, Mistral, OpenAI, OpenRouter, xAI or an address you fill in | When you connect it or ask something, with your own key; [what it sends](ask-deckhost.md#what-it-sees) |
| Ask DeckHost, with a local model | The server address you fill in, normally this computer | When you connect it or ask something |
| Local API | Nothing goes out; apps on this computer you add connect to DeckHost with a key. With webhooks from the network on, other devices in it can call your webhooks | When you turn it on |

**AI assistants** that you connect through the [local API](api.md) see your profiles, action settings, variables and key pictures, and pass what they read on to their maker. Passwords and other secret settings are never given out. DeckHost itself contacts an AI service only when you connect one in [Ask DeckHost](ask-deckhost.md) and ask it something.

**The programs you use:** the [welcome guide](getting-started.md#the-welcome-guide) looks at how often you start your programs, which your system already keeps, to offer them as keys. It does so only when that step opens, and the list is neither kept nor sent.

**Crash reports** stay on your computer. DeckHost offers to report one after a crash, by opening a GitHub issue in your browser that you can read and change first. **Support bundles** are files you save and share yourself.
