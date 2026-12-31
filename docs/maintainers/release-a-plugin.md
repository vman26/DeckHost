# Release your plugin

You have a package that passes `--check-plugin`. Now you put it on GitHub, so people can install it, and list it in DeckHost's
store, so they can find it. This works the same for action and device plugins.

## 1. Put it on GitHub

Make a new, public repository on GitHub and push your project to its `main` branch. The template brought a workflow
(`.github/workflows/build.yml`) that builds every push.

## 2. Release a version

1. Set the version, such as `1.0.0`. It's in **three places**, and they should be the same: `plugin.json`, `<Version>` in the
   `.csproj`, and for an action plugin `Version` in your plugin class. The store uses the one in `plugin.json`.
2. Commit and push that.
3. Push a tag with the same version:

```
git tag v1.0.0
git push origin v1.0.0
```

The workflow builds the package and makes a GitHub release with the zip. Look under **Actions** in your repository if it doesn't appear.

## 3. Install it like your users do

In DeckHost: **Plugins → Discover → More places to get plugins → From GitHub**. Fill in your repository's address and click **Install**.
You can share that address right away; the store is the next step.

## 4. List it in the store

[**Open an "Add a plugin" issue**](https://github.com/vman26/deckhost-plugins/issues/new?template=add-plugin.yml) and give your repository's address.
A workflow reads your release and makes the entry. A maintainer looks at it once. After that your plugin is in **Plugins → Discover** for everyone.

What the maintainer looks at:

- The plugin does what its description says.
- `permissions` in `plugin.json` lists what it does: network, starting programs, files, and so on.
- No malware, hidden network access or tracking without consent.

## 5. Release an update

Change the version, push, push a new tag. That's all: the store has it within about six hours, and DeckHost offers it to your users.

A maintainer looks again only when something needs it: a new permission, a lower version, another plugin id, or a package that fails the checks.

## More about the store entry

### Write the entry yourself

Is your package not on GitHub, or do you want to choose the category? Add `plugins/<your plugin id>.json` to
[`vman26/deckhost-plugins`](https://github.com/vman26/deckhost-plugins) in a pull request. Its README has an example.

| Field | |
|---|---|
| `id`, `name`, `author`, `description`, `version` | Required; `id` and `version` must match the package's `plugin.json`. |
| `download_url`, `sha256` | Where the zip is (https) and its SHA-256: DeckHost refuses a download that doesn't match. |
| `repository`, `page`, `icon` | Optional links (https); the store shows the icon and opens the page. |
| `category` | Optional: Audio, Streaming, Smart home, Productivity, … (DeckHost guesses one otherwise). |
| `permissions` | What the plugin does beyond drawing and reacting to input; shown in the store. |
| `platforms` | Optional: the systems it runs on, `windows`, `macos`, `linux`. Leave it out for a DeckHost plugin that runs everywhere; a Stream Deck package's systems are read from its manifest (`tools/platforms.py`, the `platforms.json` DeckHost reads). The store's systems filter uses them. |
| `license` | The plugin's license, e.g. `MIT`, `GPL-3.0-or-later`, `Proprietary`. |
| `auto_update` | Optional, `false` to update only through pull requests. |
| `purchase_url`, `price` | For a **paid** plugin, instead of `download_url`/`sha256`: the store shows **Buy**, which opens the page; buyers install the file they get with **From a file**. |

### Selling plugins

The catalog lists paid plugins like free ones; payment and delivery are up to the author (a shop
such as Gumroad, Lemon Squeezy or Ko-fi, or your own site). The plugin API is MIT and DeckHost's
license explicitly allows plugins of any license ([NOTICE](https://github.com/vman26/DeckHost/blob/main/NOTICE.md)),
so a paid, closed plugin is fine. If DeckHost later sells plugins itself, the same `purchase_url`
field is where its checkout goes.
