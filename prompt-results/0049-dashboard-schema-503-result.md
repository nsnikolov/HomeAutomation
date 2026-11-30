# HomeAutomation — Diagnose Dashboard HTTP 503 after migrations 012/013

- Промпт: [`0049-dashboard-schema-503.md`](../docs/prompts/0049-dashboard-schema-503.md)
- Дата и час: 2026-11-25 09:32:53 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `99dc88b12b12` (2026-11-25 09:32:47, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The dashboard returned HTTP 503 because migrations 012 and 013 were missing from `homeautomation.schema_migrations`. The live database already had all four columns and three constraints, and both dashboard read queries succeeded with `home_runtime`. Backend startup passed because its readiness check excludes dashboard migrations.

**Required manual action:** Run the [documented SQL statement](../README.md:106) with the migration account to record both applied migrations and their checksums, then refresh the dashboard. No migration rerun, grant change, or backend restart is needed. I left the live database untouched.

The backend now logs missing migration names and sanitized MySQL error codes. The dashboard distinguishes incomplete migration history from a database read failure.

On isolated MySQL 8.0.46, the regression test reproduced the 503 and verified HTTP 200 after recording the two entries. Both builds passed. Backend tests reported 163 passed and 9 opt-in tests skipped. All 44 frontend tests passed.

Archived the prompt and committed locally as `99dc88b`. Nothing was pushed.

## Файлове в commit

- `README.md`
- `src/backend/HomeAutomation.Api/MonitoringDashboardEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
