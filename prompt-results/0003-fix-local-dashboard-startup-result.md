# 0003 — Fix Local Startup and Verify Home Automation Dashboard

- Промпт: [`0003-fix-local-dashboard-startup.md`](../docs/prompts/0003-fix-local-dashboard-startup.md)
- Дата и час: 2026-11-21 10:39:34 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `18ddc02183d9` (2026-11-21 10:39:22, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**Fixed.** Chrome returned `ERR_CONNECTION_REFUSED` because Vite was not running and nothing was listening on port 5173. The API was also idle when I checked. I started both services using the existing workflow and left them running on loopback. Open **[http://localhost:5173](http://localhost:5173)**.

### Verification

- **HTTP:** The frontend, API liveness, and MySQL readiness returned `200`. Vite successfully proxied readiness to the API. Anonymous property and SignalR requests returned `401`.
- **MySQL:** The configured runtime account read persisted telemetry, and a newer sample confirmed that the simulator was writing to the initialized schema.
- **Chrome:** The sign-in form rendered with no critical console errors. Viewer credentials were unavailable, so authenticated property and device views, energy charts, and live SignalR updates remain unverified.
- **Builds and tests:** .NET Release and frontend production builds passed. All 13 backend tests and 3 frontend tests passed.

### Restart locally

```powershell
# First terminal, from the repository root
dotnet run --project src/backend/HomeAutomation.Api

# Second terminal, from the repository root
Set-Location src/frontend/home-automation-web
npm.cmd run dev
```

Run `npm.cmd ci` before starting Vite on a fresh checkout or after the lockfile changes. The [README](../README.md) now covers startup, shutdown, VS Code debugging, and occupied ports.

Committed the documentation and [prompt archive](../docs/prompts/0003-fix-local-dashboard-startup.md) as `18ddc02`. **Next step:** sign in with the existing viewer account and verify device details, energy history, and live updates in that session.

## Файлове в commit

- `README.md`
