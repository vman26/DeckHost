# Several actions on one control

A key can do more than one thing. **What it does** in Setup is one list with a row for each way you use the key:

- **Press**: what a press runs.
- **Press twice**: what two quick presses run.
- **Hold**: what holding the key down runs.

On a knob the first row is **Turn or press**, since the same action handles both.

For conditions, loops and branches, use a [workflow](workflows.md).

## Adding an action

- **Add a step** or **Add an action** in a row opens the search; the action you choose goes in that row. **Show all actions** there has the whole list.
- Or drag an action from **Actions** and **hold it over the key** for 3 seconds. Setup then shows the places it can go: **Press** (replaces what a press does), **Then** (runs after it), **Press twice** and **Hold**. Drop it on one. Dropping it on the key itself replaces everything the key did, and a message offers **Undo**.

## Steps

A row can have several steps, which run in order. Click a step to see its settings. Drag **⠿** to put it at another place or in another row, or use **⋯** next to it. **Wait first** lets a step wait before it runs; the device keeps working meanwhile. A Stream Deck plugin's step has **Plugin settings…** for the plugin's own page, and each step has settings of its own, also when the same action is there twice.

## Taking turns

With two steps or more under Press you can choose **Take turns** instead of **Same every time**: the first press runs the first set, the next press the second, and so on. Made for pairs such as mute and unmute. Each set can show its own title.

## When a press runs

A press runs at once. When the key also has something under **Hold**, it runs when you let go; with something under **Press twice** it runs a moment after that, to see whether a second press follows. Setup says so below the list.

## Actions that work alone

**Folder** and **Back** can't share a key with other actions. Neither can **App Volume** when it fills itself or shows volume keys next to it; set to anything else, it can be a step like any other action.

## Multi Action, Multi Action Switch and Key Logic

These were actions of their own before 0.2.0. Your keys with them work as they did, and so do the ones in Stream Deck profiles you import: they open in the same list.

## Turning it into a workflow

**Open as workflow** below the list makes a workflow that does exactly the same, which you can then extend. **Undo** takes it back.
