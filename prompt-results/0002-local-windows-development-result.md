# 0002 — Prepare Home Automation for Local Windows Development Without Docker

- Промпт: [`0002-local-windows-development.md`](../docs/prompts/0002-local-windows-development.md)
- Дата и час: 2026-11-21 09:46:24 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `a68737384a98` (2026-11-21 09:46:14, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Windows development is ready without Docker. Committed as `a687373`. The working tree is clean, and the [prompt archive](../docs/prompts/0002-local-windows-development.md) includes the original request and execution summary.

The API now requires an explicit MySQL host, port, schema, user, and password. The [Windows setup guide](../README.md) covers Development User Secrets, separate migration and runtime accounts, and combined or separate VS Code debugging.

### Start locally

Use an approved, dedicated `homeautomation` schema and confirm the actual MySQL TCP port. The [provisioning example](../database/windows-setup.example.sql) shows the permissions the database owner needs to grant. Then configure User Secrets and run the documented migration and viewer bootstrap commands.

```powershell
# From the repository root
dotnet run --project src/backend/HomeAutomation.Api

# In a second PowerShell terminal
Set-Location src/frontend/home-automation-web
npm.cmd ci
npm.cmd run dev
```

Open **http://localhost:5173**. Vite forwards API and SignalR requests to `http://localhost:5080`.

### Verification and remaining work

- **Passed:** .NET Release build, 13 backend tests, clean npm restore, frontend production build, and 3 frontend tests.
- **Verified locally:** `dotnet run` rejected missing settings and an invalid port. The API and Vite started on the documented ports. The proxy returned HTTP 200 for liveness, 401 for an unauthenticated API request, and 503 for readiness with MySQL unavailable.
- **SQL review:** The migrations were preserved. MySQL enforces the schema’s `CHECK` constraints from 8.0.16, and the telemetry writer requires 8.0.19 or later for its upsert syntax. The installed MySQL binary reports 8.0.46. [MySQL CHECK constraints](https://dev.mysql.com/doc/refman/8.0/en/create-table-check-constraints.html) · [MySQL upsert syntax](https://dev.mysql.com/doc/refman/8.0/en/insert-on-duplicate.html)

**Next step:** obtain approved schema access and scoped credentials, then run the migrations and verify dashboard sign-in and telemetry ingestion. The shared MySQL80 instance was left untouched.

## Файлове в commit

- `.vscode/launch.json`
- `.vscode/tasks.json`
- `README.md`
- `database/windows-setup.example.sql`
- `src/backend/HomeAutomation.Api/HomeAutomation.Api.csproj`
- `src/backend/HomeAutomation.Api/Operations.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/Properties/launchSettings.json`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/vite.config.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
