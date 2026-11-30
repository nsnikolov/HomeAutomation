# HomeAutomation — Cross-Agent Context, Documentation and Automatic Handoff

- Промпт: [`0051-cross-agent-context-and-handoff.md`](../docs/prompts/0051-cross-agent-context-and-handoff.md)
- Дата и час: 2026-11-25 10:57:28 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `6856208535aa` (2026-11-25 10:57:20, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Set up a shared handoff for Codex and Claude Code. Committed locally as `6856208` without pushing.

- **Codex** loads the root `AGENTS.md`, which directs it to read the handoff, inspect Git status and recent commits, and update the handoff after meaningful work. The existing Graphify guidance was preserved. [AGENTS.md](../AGENTS.md) · [Codex project instructions](https://developers.openai.com/codex/guides/agents-md/)
- **Claude Code** loads `CLAUDE.md`, which imports both the shared rules and the handoff. Use `/memory` to confirm the imports when Claude Code is available. [CLAUDE.md](../CLAUDE.md) · [Claude Code import documentation](https://code.claude.com/docs/en/memory#using-claude-md-imports)
- **The handoff** records shipped functionality, operating limits, known unresolved issues, and the last verified build and test results. The README links to it, and the original request is archived as prompt 0051. [AI_HANDOFF.md](../docs/AI_HANDOFF.md) · [Archived prompt](../docs/prompts/0051-cross-agent-context-and-handoff.md)

To switch agents, start the next session in the same repository and branch and give it the next task. Both agents use the same handoff and Git history.

Verified both import paths, 115 local links and anchors, the archived prompt text, and eight commit references. Claude Code was unavailable locally, so its loading behavior was verified statically. This was a documentation-only change.

## Файлове в commit

- `AGENTS.md`
- `CLAUDE.md`
- `README.md`
- `docs/AI_HANDOFF.md`

Ръчни команди и отворени въпроси: виж финалното резюме.
