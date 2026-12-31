# DeckHost license notice

DeckHost — a host for control surfaces (MiraBox N4 Pro, Elgato Stream Deck, Ajazz decks, Web Deck, USB devices)
Copyright (C) 2026 Marco Veltman and DeckHost contributors

This program is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. See [`LICENSE`](LICENSE).

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without
even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU
General Public License for more details.

## The plugin API is MIT

`DeckHost.Contracts` (the interfaces and records plugins are built against) and the plugin
template in `plugins/` are licensed under the **MIT License** (see their own `LICENSE` files), so
plugins can use any license, free or paid.

## Additional permission (GPL-3.0 section 7)

As an additional permission under section 7 of the GNU GPL version 3, the copyright holders of
DeckHost give you permission to convey a covered work that is combined with, or loads at run time:

1. **plugins** (application plugins, device plugins, Stream Deck and OpenAction plugins) that
   interact with DeckHost only through the `DeckHost.Contracts` interfaces or a documented plugin
   protocol, whatever their license; and
2. **platform and vendor libraries** that DeckHost uses but doesn't ship the source of, such as
   the Microsoft Edge WebView2 runtime and SDK, the operating system's own libraries and device
   makers' SDKs,

without the terms of the GPL applying to those plugins or libraries. This permission doesn't
change the license of DeckHost itself: DeckHost, and changed versions of it, stay under the GPL.

You may remove this additional permission from your own changed versions of DeckHost.

## Third-party code

DeckHost uses third-party packages under their own licenses (MIT, BSD, Apache-2.0); see the
[architecture page](docs/maintainers/architecture.md#third-party-code). The StreamDock SDK
(`native/StreamDock-SDK`) is © MiraboxSpace, MIT License. The workflow expression engine is
[NCalc](https://github.com/ncalc/ncalc) (the `NCalcSync` package), MIT License, © its contributors; it is
used behind `WorkflowExpression` and not exposed to plugins. The MCP server for AI assistants uses the
[MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (the `ModelContextProtocol.Core` package),
Apache License 2.0, © its contributors. The Ask DeckHost panel uses the
[Anthropic C# SDK](https://github.com/anthropics/anthropic-sdk-csharp) (the `Anthropic` package), Apache License 2.0,
© Anthropic. The page of the local API contains
[Swagger UI](https://github.com/swagger-api/swagger-ui), Apache License 2.0, © SmartBear Software (its license and notice are in
`DeckHost.Core/Api/Page/swagger-ui`). Installing and updating is
[Velopack](https://github.com/velopack/velopack), MIT License, © its contributors: its updater
(`Update.exe` on Windows, and the one inside the macOS app and the AppImage) and the Windows
installers ship with DeckHost; the MSI is built with Velopack's fork of the WiX Toolset (MS-RL).

The Ajazz device plugin contains no code of others, but the USB ids, key numbers and input codes in it were
found out by the authors of [mirajazz](https://github.com/4ndv/mirajazz),
[opendeck-akp153](https://github.com/4ndv/opendeck-akp153), [opendeck-akp03](https://github.com/4ndv/opendeck-akp03) and
[opendeck-akp05](https://github.com/ambiso/opendeck-akp05). Ajazz, Soomfon, Mars Gaming, VSDinside and the other names of
decks belong to their owners; DeckHost isn't affiliated with them.

The icons of the ready-made layouts (`DeckHost.App/Assets/ready-made`) are
[Material Design Icons](https://pictogrammers.com/library/mdi/), Apache License 2.0, © Pictogrammers.

*This notice isn't legal advice; for questions about using DeckHost commercially, open an issue.*
