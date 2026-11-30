# harness

Connecting the AI you already use. A connected client can read what the install holds, build
dashboards from it, save a daily insight and change what an open screen shows. The
[README](../README.md#what-you-can-ask-your-ai) has examples of what to ask.

Your AI stays outside the stack. It connects to the engine's one MCP endpoint (`/mcp`) with a token
of its own, made with `rhythm token create <name>`, and sees the harness tools in
`contracts/README.md` section 2.1.

Start with the page for your client, `chatgpt/` or `generic-mcp/`:

- [`chatgpt/`](chatgpt/README.md): ChatGPT's two routes (the OpenAI tunnel or Cloudflare), its connector
  and the daily insight as a scheduled task ([`chatgpt/daily-insight.md`](chatgpt/daily-insight.md), a
  template for any assistant with a scheduler).
- [`generic-mcp/`](generic-mcp/README.md): Claude Code, Claude Desktop and other MCP clients, the MCP
  Inspector, and a troubleshooting table.
- [`hooks/`](hooks/README.md): session hooks for coding agents (Claude Code, Codex, Cursor, Gemini CLI), off until you
  install them: one finished message of a session, through a content gate and redaction, saved as a draft through the
  capture endpoint.
- [`hooks/work-hooks.md`](hooks/work-hooks.md): work hooks for Claude Code and Codex sessions you run outside T3, off
  until you switch them on per folder: a brief from Rhythm when a session starts, and one ask for a receipt at the end of a
  turn that changed the code; their own read-only token.
- [`../docs/dev/agent-work.md`](../docs/dev/agent-work.md): agent work, the hub: tickets, claims, receipts, dispatch
  to T3, the model pool, and the Agent Team and Projects pages.
- [`memory.md`](memory.md): Rhythm's own memories for an AI client, with `memory.tools: on`: the capsule
  first, when to recall, append over a near copy, and the instructions to paste into a client.

The dashboard design guide is part of the engine, as the MCP resource and prompt
`rhythm://guides/dashboards`; both pages say how to give it to a client that cannot read resources.

Reaching the engine from another computer or from a hosted AI is an exposure recipe:
[`deploy/exposure/`](../deploy/exposure/README.md). What a token can do, and what never to expose, is in
[`docs/security.md`](../docs/security.md).
