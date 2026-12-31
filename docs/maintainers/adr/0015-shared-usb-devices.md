# 0015: Shared USB devices are one reviewed list, not plugins

**Status:** Accepted

## Context
The device creator ([ADR 0008](0008-generic-usb-devices.md)) lets anyone make a deck of a USB device, but everybody with the same
device had to do it again, under a name of their own.

## Decision
- A shared device is the same **data** as a description, in one file per real device in `deckhost-plugins`
  (`devices/<maker>-<model>.json`), published together as `devices.json`. It isn't a plugin package: there is no code to trust, and
  nobody has to look for a pedal in the store.
- **The maker and the model are the id**, for the file and for the device in DeckHost (`hid.<id>`). Sharing the same device again
  changes the entry instead of adding one.
- DeckHost **downloads the whole list** and matches USB ids, usage page and the device's own USB name on the computer. What is
  plugged in isn't sent.
- USB ids aren't unique (cheap pads share them), so a match is only an offer: the user presses the keys to check, then saves.
- Sharing goes through a form on GitHub and a maintainer's review, as for [shared layouts](../../profiles.md#sharing-with-everyone).
  The rules are checked there (`tools/devices.py`) and again when DeckHost reads the list (`SharedDevice`).

## Consequences
- The next owner of a device only checks it.
- An improvement in the list doesn't change a device somebody already saved; they can take it over again in the device creator.
- The one who taught a device keeps the id from their own name for it.
- Input only, as in ADR 0008. A device with screens or lights needs a device plugin.
