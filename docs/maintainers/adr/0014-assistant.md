# 0014: The assistant in the window is a client of the local API

**Status:** Accepted

## Context
Users want to change their deck by asking, without leaving DeckHost and without setting up another app. The tools for
that exist ([0013](0013-local-api.md)). DeckHost has no server or account of its own, so somebody has to pay for the AI.

## Decision
- The user brings the AI: the Claude API with their own key, or a local server that speaks the same API (`/v1/messages`:
  Ollama, LM Studio, llama.cpp). One client for both, the official `Anthropic` SDK. Claude plans (Pro, Max) are
  [not allowed](https://code.claude.com/docs/en/legal-and-compliance) in other apps; those users ask in
  Claude Code over MCP. **Open in Claude** (`ClaudeCodeConnection`) sets that up with `claude mcp add` and opens the user's own,
  unchanged Claude Code in a terminal. DeckHost doesn't run it hidden to show its answers: that would come too close to
  sending requests through the user's plan.
- The panel uses the same tools as the MCP server (`Mcp/DeckTools`), through `IDeckApi`. The MCP server makes HTTP
  requests; the panel calls `LocalApi.HandleAsync(request, app)` directly, so it works while the local API is off.
- Changes to controls happen at once and are recorded (`DeckChangeLog`), so an answer can be taken back as one undo step.
  What can't be taken back, runs programs, types or starts by itself needs a yes (`AssistantGate`): text the model reads,
  such as a key's name in an imported profile, could have asked for it.
- The loop is DeckHost's own (`DeckAssistant`) and not the SDK's tool runner, because calls wait for the user's yes.
  The history is only ever added to, which the API requires for thinking blocks and which keeps the cache.
- The key is in `assistant.json`, readable by the user only and encrypted with DPAPI on Windows. Environment variables
  such as `ANTHROPIC_API_KEY` are not used: a key for something else must not pay for this.

## Consequences
- A tool added for one assistant is there for both.
- A new action that reaches outside DeckHost must be added to `AssistantGate.ActsOutside`. Plugin actions aren't in it:
  they only run when the user presses the key, or after a yes.
- Model names are in `ClaudeModel.All` and need a release to change.
- On Linux and macOS the key is protected by file permissions only.
