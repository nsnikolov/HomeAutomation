# Small Enhancement — eWeLink Refresh and Daikin Development Defaults

- Промпт: [`0028-ewelink-refresh-daikin-development-defaults.md`](../docs/prompts/0028-ewelink-refresh-daikin-development-defaults.md)
- Дата и час: 2026-11-23 12:18:21 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `149101c9df7d` (2026-11-23 12:18:10, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**eWeLink** now defaults to five-minute polling. **Force Refresh** runs fresh discovery and telemetry sync, reports the outcome, and shows the last attempt and last successful sync. It honors backoff and quota limits and defers concurrent or rapid repeat requests.

**Daikin** manual writes default to enabled in Development and disabled in Production. Set `Daikin:EnableWrites=false` in User Secrets or `Daikin__EnableWrites=false` in the environment to disable local writes explicitly.

**Activation:** Apply migration 007 with the existing migration runner, then restart the backend. Existing eWeLink polling overrides still take precedence. The migration was verified on disposable MySQL 8.0.46. [eWeLink setup and overrides](../docs/integrations/ewelink-cloud.md)

Both builds passed. Backend tests recorded **123 passed** and 3 opt-in Tuya skips. All **27 frontend tests** passed. No live provider requests or device commands were sent.

Committed locally as `149101c`. Nothing was pushed.

## Файлове в commit

- `database/migrations/007_ewelink_sync_budget.sql`
- `docs/integrations/daikin-onecta.md`
- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/appsettings.Development.json`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`

Пълен списък: `git show --name-only 149101c9df7d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
