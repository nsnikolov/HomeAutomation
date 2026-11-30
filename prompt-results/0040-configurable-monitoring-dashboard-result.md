# HomeAutomation — Milestone 5A: Configurable Multi-Property Monitoring Dashboard

- Промпт: [`0040-configurable-monitoring-dashboard.md`](../docs/prompts/0040-configurable-monitoring-dashboard.md)
- Дата и час: 2026-11-24 14:44:56 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `bdbbb70d786a` (2026-11-24 14:44:47, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented the configurable, read-only monitoring dashboard in local commit `bdbbb70`. The prompt was archived, and the commit was not pushed.

- Each property has a shared layout. Operators, admins, and owners can create, reorder, hide, and preview groups and multi-value widgets in compact or detailed mode. Widgets can link to existing internal provider or device pages.
- The dashboard reads saved Growatt, Daikin ONECTA, eWeLink, and Tuya measurements. Simulator values appear only when explicitly selected and are labeled. Missing or undated readings show `—`, and removed sources retain their widget bindings.
- Each value ages independently. Green means under five minutes, blue means five to under sixty minutes, and gray means sixty minutes or older. Groups and widgets default to two rendered rows when more content is available. Their expansion states survive telemetry updates.

**Verified** both builds, 163 backend tests, and 38 frontend tests. Seven unrelated opt-in database tests were skipped. Migration and persistence checks ran against isolated MySQL 8.0.46. Headless Chrome confirmed desktop, tablet, and mobile layouts, refresh behavior, and navigation.

**To activate**, apply migration `011_monitoring_dashboard.sql`, restart the API, and open **Configure dashboard** with an editor role. Existing Viewer accounts remain read-only, and properties start with an empty layout. The live database was not migrated. [Setup guide](../README.md#configurable-monitoring-dashboard)

## Файлове в commit

- `README.md`
- `database/migrations/011_monitoring_dashboard.sql`
- `docs/architecture/03-frontend-architecture.md`
- `docs/architecture/04-data-model.md`
- `src/backend/HomeAutomation.Api/MonitoringDashboardEndpoints.cs`
- `src/backend/HomeAutomation.Api/MonitoringDashboardNotifier.cs`
- `src/backend/HomeAutomation.Api/MonitoringEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Application/MonitoringDashboard.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/DashboardSources.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`

Пълен списък: `git show --name-only bdbbb70d786a`.

Ръчни команди и отворени въпроси: виж финалното резюме.
