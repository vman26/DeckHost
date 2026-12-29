# 0014: The assistant in the window is a client of the local API

**Status:** Accepted

## Context
Users want to change their deck by asking, without leaving DeckHost and without setting up another app. The tools for
that exist ([0013](0013-local-api.md)). DeckHost has no server or account of its own, so somebody has to pay for the AI.

## Decision
- The user brings the AI and DeckHost prefers none: `AiService.All` lists the services. The setup form starts without a
  choice, and lists them by name.
- Three protocols behind `IAiModel`. **Claude**: the official `Anthropic` SDK. **Responses**: OpenAI, whose newest models
  only use tools there, and xAI. **Chat Completions**: every other service, "Another service" and local servers. The last
  two are plain HTTP (`AiHttp`) and not a client library, because Gemini, DeepSeek and OpenRouter add fields to an answer
  that must come back unchanged, and the libraries drop them.
- Models come from the service's own list, with a suggestion (`AiService.Preferred`), so new ones need no release. Only
  Claude's are in the code (`ClaudeModel`), with what each one is good for.
- Plans (ChatGPT Plus, Claude Pro, …) don't come with an API, and Anthropic for one
  [doesn't allow](https://code.claude.com/docs/en/legal-and-compliance) them in other apps. `AiAppConnection` instead connects
  the company's own, unchanged app over MCP (`AiApp.All`: Codex, Claude Code, Copilot CLI, Antigravity CLI) and opens it.
  Claude Desktop (Windows, macOS) gets a desktop extension (`ClaudeExtension`, an `.mcpb` file) that the user installs from
  Claude's settings: its configuration file needs a restart, is in one of several folders on Windows, and Claude has removed servers from it;
  opening the extension with Claude attached it to a chat on Windows. Cursor gets an entry in its MCP servers file; for other
  apps DeckHost shows the steps. All of them count as connected once they start DeckHost.
  DeckHost doesn't run it hidden to show its answers.
- The panel uses the same tools as the MCP server (`Mcp/DeckTools`), through `IDeckApi`. The MCP server makes HTTP
  requests; the panel calls `LocalApi.HandleAsync(request, app)` directly, so it works while the local API is off.
- Changes to controls happen at once and are recorded (`DeckChangeLog`), so an answer can be taken back as one undo step.
  What can't be taken back, runs programs, types or starts by itself needs a yes (`AssistantGate`): text the model reads,
  such as a key's name in an imported profile, could have asked for it.
- The loop is DeckHost's own (`DeckAssistant`) and not the SDK's tool runner, because calls wait for the user's yes.
  The history is only ever added to, which the API requires for thinking blocks and which keeps the cache.
- Each service's key is in `assistant.json`, readable by the user only and encrypted with DPAPI on Windows. Environment variables
  such as `ANTHROPIC_API_KEY` are not used: a key for something else must not pay for this.

## Consequences
- A tool added for one assistant is there for both.
- A new action that reaches outside DeckHost must be added to `AssistantGate.ActsOutside`. Plugin actions aren't in it:
  they only run when the user presses the key, or after a yes.
- A service whose API changes needs a change here; its answers are scripted in `AssistantServicesTests`.
- Pictures of keys only go to Claude and OpenAI: elsewhere it depends on the model, and one that can't refuses the request.
- On Linux and macOS the key is protected by file permissions only.
