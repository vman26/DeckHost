# Local API and AI control

Other programs on your computer can use DeckHost: scripts, home automation, and AI assistants such as ChatGPT, Claude or Gemini. They can look at your layouts, press keys, switch profiles, set variables, start workflows and, if you allow it, change what keys do.

## What you can do with it

| Who | For example |
|---|---|
| **An AI assistant** | "What does every key on this page do?", "Make a Streaming page with start, stop, mute and a clock", "Build a workflow that mutes my microphone and pauses the music when I press Ctrl+Alt+M", "Clear the bottom row" |
| **A script** | Show the status of your build on a key, switch profiles when a job starts, press a key every morning, save a picture of a key |
| **A webhook** | The doorbell, Home Assistant or a shortcut on your phone starts a workflow |

This page was made through the AI tools: seven keys and a workflow that starts from the key, a hotkey or a webhook.

![A deck with a clock, media keys, a microphone key, a Focus workflow, a counter and a build status](images/api-deck.png)

![The Focus workflow in the editor: three When nodes lead to Microphone Mute, a wait and Play / Pause](images/api-workflow.png)

## Give an app access

It is **off** until you turn it on: ☰ → DeckHost settings → **Local API and AI** → **Let other apps on this computer control DeckHost**. After that, still no app has access until you add it:

1. Type the app's name, choose what it may do, and click **Add and make a key**. The key shows in the app's row; **Copy key** copies it.
2. Give the key to the app. For an AI app or a webhook, **Connect ▾** copies the text you need.

![The list of apps with access, each with its key, what it may do and when it was last used](images/api-apps.png)

| It may | What that allows |
|---|---|
| **Only call webhooks** | Starting workflows that wait for a [webhook](#webhooks). For other services and devices. |
| **Use the deck** | Looking, pressing keys, switching profiles, variables and webhooks. Pressing a key runs its action for real. |
| **Use it and change keys** | That, and putting actions and workflows on keys, clearing keys, new profiles and pages. This includes actions that start programs, so choose it only for apps you trust. |

The list shows every app with access and when it last used it. You can change what an app may do at any time, give it a **New key**, or **Remove** it; both work at once and don't affect the others. DeckHost's log names the app for everything it changed or pressed. Treat a key like a password.

## AI control

To ask without leaving DeckHost, use the [Ask DeckHost](ask-deckhost.md) panel. This part is for AI apps you already have, and works with the plan you have there (ChatGPT, Claude, GitHub Copilot, Google AI).

DeckHost has an MCP server (Model Context Protocol), which Codex, Claude, GitHub Copilot, Google Antigravity, Cursor, LM Studio and other assistants can use.

For Claude Desktop, Codex, Claude Code, Copilot CLI and Antigravity CLI, the Ask DeckHost panel [does these steps for you](ask-deckhost.md#with-a-plan-instead-of-a-key).

1. Add the assistant to the list, with **Use it and change keys** if it should set up your deck.
2. For **Codex, Claude Code, Copilot CLI and Antigravity CLI**: **Connect ▾** → **Copy the command for …**, and run it in a terminal. The desktop apps of ChatGPT, GitHub Copilot and Google Antigravity use the same configuration as these; restart them afterwards. Without the terminal app, use the command and arguments from the MCP configuration below: in ChatGPT under Settings → MCP servers → Add server, in GitHub Copilot under Customize → MCP, and for Antigravity in `~/.gemini/config/mcp_config.json`.
   For **Claude Desktop on Linux, Cursor, LM Studio** and others: **Connect ▾** → **Copy the MCP configuration**, and paste it into the app's MCP configuration (in Claude Desktop: Settings → Developer → Edit Config), then restart the app. If the file already has `mcpServers`, add only the `deckhost` part to it.
3. Ask for something.

DeckHost has to be running. The assistant must say it wants to replace a key that already does something, and changes to the device you are editing can be undone with Ctrl+Z. Some limits: it can't fill in passwords for you unless you type them to it, set up Stream Deck plugin actions that have a settings page of their own (it can place them; you finish them in the editor), or change folders.

What the assistant reads (names, settings, pictures of keys, variables) goes to the company behind it. Passwords and other secret settings are never given out.

If the tools stop working after a DeckHost update, restart the AI app: the update closed DeckHost's side of the connection.

## Webhooks

A workflow can start when another program opens an address.

1. In the [workflow editor](workflows.md#workflows-that-start-by-themselves), set the When node to **A webhook is called** and give it a name, such as `doorbell`.
2. In DeckHost settings → Local API and AI, add the app that will call it with **Only call webhooks**, click **Connect ▾** → **Copy a webhook address with this key**, and change `my-hook` in the address to that name.
3. Open the address from the other program, with POST or GET.

```sh
curl -X POST "http://127.0.0.1:9124/api/v1/webhooks/doorbell?key=KEY" -d "Front door"
```

The text sent along (the body, or `?text=` in the address) goes into the variable the When node names, up to 64 KB. To call webhooks from a phone or a smart home hub, turn on **Take webhooks from other devices on my network**. From there DeckHost only takes keys that may only call webhooks, and nothing but webhooks. On your network the address isn't encrypted: use it on a network you trust.

## Using the API from a script

Add the script to the list and send its key with every request, as `Authorization: Bearer <key>` or in the `X-DeckHost-Key` header. Bodies and answers are JSON; a refused request answers `{"error": "…"}` with what is wrong.

```sh
KEY=…
curl -H "Authorization: Bearer $KEY" http://127.0.0.1:9124/api/v1/devices
curl -H "Authorization: Bearer $KEY" -d '{"layout":"Streaming"}' http://127.0.0.1:9124/api/v1/devices/web.deck/show
```

| Request | What it does |
|---|---|
| `GET /api/v1` | DeckHost's version, and whether this app may change keys |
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

These need an app with **Use it and change keys**:

| Request | What it does |
|---|---|
| `PUT /layouts/{layout}/controls/{control}` | Puts an action or a workflow on a control, or changes its settings or look |
| `DELETE /layouts/{layout}/controls/{control}` | Clears a control |
| `POST /layouts` `{"device","name"}` | Adds a profile |
| `POST /layouts/{layout}/pages` `{"name"}` | Adds a page to a profile |

Show the result of a build on a key that has the **Show Variable** action with the variable `build`:

```sh
curl -X PUT -H "Authorization: Bearer $KEY" -d '{"value":"Passed"}' http://127.0.0.1:9124/api/v1/variables/build
```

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
