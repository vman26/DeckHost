# Local API and AI control

Other programs on your computer can use DeckHost: scripts, home automation, and AI assistants such as Claude. They can look at your layouts, press keys, switch profiles, set variables, start workflows and, if you allow it, change what keys do.

It is **off** until you turn it on: ☰ → DeckHost settings → **Local API and AI** → **Let other apps on this computer control DeckHost**.

| Setting | What it allows |
|---|---|
| **Let other apps on this computer control DeckHost** | Looking, pressing keys, switching profiles, variables and webhooks. Pressing a key runs its action for real. |
| **Let them change keys and profiles** | Putting actions and workflows on keys, clearing keys, new profiles and pages. This includes actions that start programs, so turn it on only for apps you trust. |
| **Take webhooks from other devices on my network** | Calling webhooks from a phone or a smart home hub. Everything else stays on this computer. |

Treat the key like a password. **Make new keys** stops the old ones at once.

## AI control

DeckHost has an MCP server (Model Context Protocol), which Claude Desktop, Claude Code, Cursor and other assistants can use.

1. Turn on the local API, and **Let them change keys and profiles** if the assistant should set up your deck.
2. For **Claude Code**: click **Copy command for Claude Code** and run it in a terminal.
   For **Claude Desktop** and others: click **Copy MCP configuration** and paste it into the app's MCP configuration (in Claude Desktop: Settings → Developer → Edit Config), then restart the app. If the file already has `mcpServers`, add only the `deckhost` part to it.
3. Ask for something: "Make a page with my most used OBS scenes", "Mute the microphone and pause the music when I press the last key", "What does key 3 do?"

DeckHost has to be running. The assistant must say it wants to replace a key that already does something, and changes to the device you are editing can be undone with Ctrl+Z. Some limits: it can't fill in passwords for you unless you type them to it, set up Stream Deck plugin actions that have a settings page of their own (it can place them; you finish them in the editor), or change folders.

What the assistant reads (names, settings, pictures of keys, variables) goes to the company behind it. Passwords and other secret settings are never given out.

If the tools stop working after a DeckHost update, restart the AI app: the update closed DeckHost's side of the connection.

## Webhooks

A workflow can start when another program opens an address.

1. In the [workflow editor](workflows.md#workflows-that-start-by-themselves), set the When node to **A webhook is called** and give it a name, such as `doorbell`.
2. In DeckHost settings → Local API and AI, click **Copy with key** and change `my-hook` in the address to that name.
3. Open the address from the other program, with POST or GET.

```sh
curl -X POST "http://127.0.0.1:9124/api/v1/webhooks/doorbell?key=WEBHOOK_KEY" -d "Front door"
```

The text sent along (the body, or `?text=` in the address) goes into the variable the When node names, up to 64 KB. The webhook key only calls webhooks, so it is safe to paste into other apps. On your network the address isn't encrypted: use it on a network you trust.

## Using the API from a script

Send the key with every request, as `Authorization: Bearer <key>` or in the `X-DeckHost-Key` header. Bodies and answers are JSON; a refused request answers `{"error": "…"}` with what is wrong.

```sh
KEY=…
curl -H "Authorization: Bearer $KEY" http://127.0.0.1:9124/api/v1/devices
curl -H "Authorization: Bearer $KEY" -d '{"layout":"Streaming"}' http://127.0.0.1:9124/api/v1/devices/web.deck/show
```

| Request | What it does |
|---|---|
| `GET /api/v1` | DeckHost's version, and whether changes are allowed |
| `GET /devices` | Devices with their controls, what each can do, and the layout shown |
| `POST /devices/{device}/show` `{"layout"}` | Shows a layout, by id or a profile by name |
| `POST /devices/{device}/controls/{control}/input` `{"input","times"}` | `press` (default), `hold`, `turn-left`, `turn-right`, `swipe-left`, `swipe-right` |
| `GET /devices/{device}/controls/{control}/picture` | What the control shows now, as a PNG |
| `GET /layouts?device=` | Profiles, pages and folders |
| `GET /layouts/{layout}` | What each control does |
| `GET /actions?search=` | Actions with their settings |
| `GET /workflow-nodes` | The kinds of workflow nodes, with their settings and outputs |
| `GET /variables` | Variables with their values |
| `PUT /variables/{name}` `{"value"}`, `DELETE /variables/{name}` | Sets or removes a variable of yours |
| `POST /webhooks/{name}?key=` | Starts the workflows that wait for this webhook |

These need **Let them change keys and profiles**:

| Request | What it does |
|---|---|
| `PUT /layouts/{layout}/controls/{control}` | Puts an action or a workflow on a control, or changes its settings or look |
| `DELETE /layouts/{layout}/controls/{control}` | Clears a control |
| `POST /layouts` `{"device","name"}` | Adds a profile |
| `POST /layouts/{layout}/pages` `{"name"}` | Adds a page to a profile |

An action on a key:

```json
{
  "action": "deckhost.plugin.builtin:builtin.counter",
  "settings": { "step": 5 },
  "text": "Score",
  "backgroundColor": "#1E293B"
}
```

What you leave out stays as it is while the action stays the same. A control that has a different action is only changed with `"replace": true`. Secret settings read as `(hidden)`; sending that back keeps them.

A workflow that counts when a webhook is called:

```json
{
  "workflow": {
    "nodes": [
      { "id": "when", "kind": "trigger", "settings": { "on": "webhook", "hook": "doorbell" } },
      { "id": "count", "kind": "action", "action": "deckhost.plugin.builtin:builtin.counter" }
    ],
    "links": [ { "from": "when", "to": "count" } ]
  }
}
```

The answer's `note` says so when a link was left out because it can't be.
