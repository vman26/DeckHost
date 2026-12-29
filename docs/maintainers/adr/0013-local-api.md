# 0013: A local API, off by default, with AI control as its client

**Status:** Accepted

## Context
Scripts, other apps and AI assistants need a way to use DeckHost, and workflows need to start from outside. DeckHost
can start programs and holds secrets in its settings, so whatever listens is also a way in: for other programs, for
web pages the user has open, and for other devices on the network.

## Decision
- One HTTP and JSON API at `/api/v1` on `127.0.0.1:9124`, **off** until the user turns it on. The user adds
  each app by name; it gets a key of its own in `api.json` (readable by the user only), so the list shows who has access
  and when they last used it, and one can be removed without the others noticing. Requests must come over loopback and name this computer in `Host`,
  so a web page can't reach it by pointing its own name here; there are no CORS headers.
- What an app may do is set per app: only call webhooks, use the deck, or also change what controls do.
- A webhook's key can stand in the address. Only webhooks can be opened to the network, and from there only keys that
  open nothing else are taken.
- Changes go through the editor (`IDeckEditor`, `MainViewModel.Api.cs`) and not to the host or `profiles.json`: the
  canvas, saving, undo and validation then behave as for a change by hand. Secret settings are never returned.
- AI control is `DeckHost --mcp`, a Model Context Protocol server on standard input and output, which the AI app starts
  itself as `DeckHost --mcp <app id>`; the id picks the app, and the key stays out of its configuration. Each tool is one API call, so what the user allows that app counts for it too, and it holds no state. It uses the
  official SDK's core package.
- The server is a small one on `TcpListener`, like the Web Deck's: `HttpListener` needs administrator rights on
  Windows for some addresses, and ASP.NET Core would add its framework to every package.

## Consequences
- One place decides what callers may do, whether they are scripts or assistants.
- Another program running as the same user can read `api.json`. It could read `profiles.json` as well; the key keeps
  out web pages, other users and other devices, not malware.
- A change to `/api/v1` that breaks callers needs `/api/v2`.
- Webhooks from the network are plain HTTP: someone who can read the network's traffic can read that key.
- An MCP server that an AI app keeps running is closed when an update replaces the program, so that app may need a restart.
