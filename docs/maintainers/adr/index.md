# Decisions

Architecture decision records: why DeckHost is built the way it is. Each one says what was decided, why, and what it costs. A new decision that changes an old one gets a new record and marks the old one *Replaced*.

| | Decision | Status |
|---|---|---|
| [0001](0001-dependency-rule.md) | Contracts ← Core ← App → device plugins | Accepted |
| [0002](0002-single-worker.md) | One worker owns the host's state | Accepted |
| [0003](0003-plugin-api.md) | Plugins compile against Contracts; the API only grows | Accepted |
| [0004](0004-immutable-bindings.md) | Bindings and profiles are immutable records | Accepted |
| [0005](0005-profile-migrations.md) | Profiles carry a version and migrate forward | Accepted |
| [0006](0006-workflows.md) | Workflows are a graph run on the host worker | Accepted |
| [0007](0007-in-process-plugins.md) | DeckHost plugins run in their own process | Accepted |
| [0008](0008-generic-usb-devices.md) | Generic USB devices are descriptions, learned by pressing | Accepted |
| [0009](0009-firmware-updates.md) | Firmware updates go through the host, written by the device plugin | Accepted |
| [0010](0010-license.md) | GPL-3.0 for DeckHost, MIT for the plugin API | Accepted |
| [0011](0011-device-descriptor.md) | The device descriptor is DeviceDefinition, grown in place | Accepted |
| [0012](0012-device-plugin-packages.md) | Device plugins are plugin packages | Accepted |
| [0013](0013-local-api.md) | A local API, off by default, with AI control as its client | Accepted |
| [0014](0014-assistant.md) | The assistant in the window is a client of the local API | Accepted |
| [0015](0015-shared-usb-devices.md) | Shared USB devices are one reviewed list, not plugins | Accepted |

Format: *Context* (what forced a choice), *Decision*, *Consequences* (good and bad). Keep them short.
