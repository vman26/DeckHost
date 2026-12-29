# 0013: A local API, off by default, with AI control as its client

**Status:** Accepted

## Context
Scripts, other apps and AI assistants need a way to use DeckHost, and workflows need to start from outside. DeckHost
can start programs and holds secrets in its settings, so whatever listens is also a way in: for other programs, for
web pages the user has open, and for other devices on the network.

## Decision
- One HTTP and JSON API at `/api/v1` on `127.0.0.1:9124`, **off** until the user turns it on. Every request needs a
  key from `api.json` (readable by the user only). Requests must come over loopback and name this computer in `Host`,
  so a web page can't reach it by pointing its own name here; there are no CORS headers.
- Changing what controls do is a second switch, also off. Looking, pressing and switching profiles work without it.
- Webhooks have a key of their own, which can stand in the address and opens nothing else. Only they can be opened to
  the network.
- Changes go through the editor (`IDeckEditor`, `MainViewModel.Api.cs`) and not to the host or `profiles.json`: the
  canvas, saving, undo and validation then behave as for a change by hand. Secret settings are never returned.
- AI control is `DeckHost --mcp`, a Model Context Protocol server on standard input and output, which the AI app starts
  itself. Each tool is one API call, so the user's switches count for it too, and it holds no state. It uses the
  official SDK's core package.
- The server is a small one on `TcpListener`, like the Web Deck's: `HttpListener` needs administrator rights on
  Windows for some addresses, and ASP.NET Core would add its framework to every package.

## Consequences
- One place decides what callers may do, whether they are scripts or assistants.
- Another program running as the same user can read `api.json`. It could read `profiles.json` as well; the key keeps
  out web pages, other users and other devices, not malware.
- A change to `/api/v1` that breaks callers needs `/api/v2`.
- Webhooks from the network are plain HTTP: someone who can read the network's traffic can read the webhook key.
- An MCP server that an AI app keeps running is closed when an update replaces the program, so that app may need a restart.
