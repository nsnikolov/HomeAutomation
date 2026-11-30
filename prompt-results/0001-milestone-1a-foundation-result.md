# 0001 — Implement Milestone 1 — Home Automation Application Foundation

- Промпт: [`0001-milestone-1a-foundation.md`](../docs/prompts/0001-milestone-1a-foundation.md)
- Дата и час: 2026-11-21 01:12:54 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `5b2fe412f1b5` (2026-11-21 01:12:26, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented Milestone 1 and committed it as `5b2fe41`. The working tree is clean. The commit includes the [original prompt and execution summary](../docs/prompts/0001-milestone-1a-foundation.md), the [chronological index](../docs/prompts/README.md), and the [repository convention](../AGENTS.md).

### What shipped

- A .NET 10 API with property-scoped viewer sign-in, versioned monitoring endpoints, health checks, and SignalR updates.
- A read-only React dashboard with room-grouped devices, capability views, alerts, and energy history.
- Six deterministic simulated devices. The background worker persists telemetry in MySQL without a browser, and installation totals count the shared household load once.
- Two SQL migrations for the property and device inventory, provider bindings, identity, and telemetry. Docker Compose, VS Code launch settings, and CI are included.

```text
HomeAutomation.slnx
src/backend/       Api, Application, Domain, Infrastructure
src/frontend/      React dashboard
tests/             xUnit unit and API integration tests
database/migrations/
docker/
docs/prompts/
```

### Verification

The Release backend and production frontend builds passed, along with **13 xUnit tests and 3 Vitest tests**. Fresh and repeat migrations passed against MySQL 8.4.13. Chrome verified sign-in, dashboard readings, historical charts, and live updates. Telemetry continued after Chrome closed and recovered after a MySQL restart.

Docker was unavailable on this machine, so Compose startup remains unverified. The milestone uses a seeded simulator property, locally provisioned viewer accounts, and raw telemetry history.

### Run locally

Copy `.env.example` to `.env`, set the local database and viewer credentials, then run `docker compose up -d --build`. Open `http://localhost:8080`. The [development guide](../README.md) also covers running and debugging the backend and frontend separately.

**Recommended next milestone:** verify the Compose launch on a Docker host, then validate Growatt account access and SPF 5000 ES telemetry coverage for the first read-only provider integration.

## Файлове в commit

- `.agents/skills/api-integration/SKILL.md`
- `.agents/skills/code-review/SKILL.md`
- `.agents/skills/dotnet-development/SKILL.md`
- `.agents/skills/home-automation/SKILL.md`
- `.agents/skills/testing/SKILL.md`
- `.dockerignore`
- `.env.example`
- `.gitattributes`
- `.github/workflows/ci.yml`
- `.gitignore`
- `.vscode/launch.json`
- `.vscode/tasks.json`

Пълен списък: `git show --name-only 5b2fe412f1b5`.
