# MyDeck

A [DeckHost](https://github.com/vman26/DeckHost) plugin for a deck.

| File | What it's for |
|---|---|
| `MyDeckModel.cs` | What the deck looks like: its keys, where they are, how big their pictures are |
| `MyDeckProtocol.cs` | The bytes the deck sends and takes |
| `MyDeckPlugin.cs` | Connects the deck to DeckHost |
| `plugin.json` | Everything people see: the name, description, `version`, `url` and `repository` |

## Build and try it

```
dotnet build
```

writes `bin/plugin/you.device.example.zip`. Install it in DeckHost (**Plugins → From a file**), turn on
**Settings → Developer → Device simulator** and open **More → Device simulator**: the deck is in its list.

The guide: https://vman26.github.io/DeckHost/maintainers/device-plugins/

## Release and publish

Push a tag (`git tag v1.0.0 && git push --tags`): the workflow in `.github/workflows/build.yml`
builds the package, attaches it to a GitHub release and prints its SHA-256. DeckHost can install it
from there (**Plugins → Discover → More places to get plugins → From GitHub**), and you can list it in the DeckHost plugin catalog:
https://github.com/vman26/deckhost-plugins
