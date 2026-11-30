# Milestone 5B — Historical Charts and Dashboard UX

- Промпт: [`0019-history-and-dashboard-ux.md`](../docs/prompts/0019-history-and-dashboard-ux.md)
- Дата и час: 2026-11-22 23:24:01 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `9a832ce2e942` (2026-11-22 23:23:53, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 5B is committed locally as `9a832ce`. The working tree is clean.

- **Tuya history** shows temperature and humidity over 24 hours, 7 days, or 30 days. Charts use timestamped datapoint reports, deduplicate repeated polls, and show gaps where readings are missing.
- **Device ordering** persists by user, property, page, and group across Dashboard, Growatt, Daikin, eWeLink, Tuya, and Devices. Cards support touch dragging and keyboard ordering. Assigned devices appear before unassigned candidates.
- **Tuya Hide and Restore** persist across refreshes and rediscovery while preserving device assignments and telemetry.

Both production builds passed, along with **105 backend tests and 19 frontend tests**. The backend suite included history and preference checks on isolated MySQL 8.0.46. The live database and credentials were untouched, and no physical commands were sent.

To activate locally, apply [migration 006](database/migrations/006_device_view_preferences.sql) to the dedicated development schema and restart the backend. Verify ordering after signing out and back in, then hide and restore a Tuya card. History begins collecting when the Tuya project has **Query Properties** access and supplies matching timestamped datapoints. Earlier readings are not backfilled, and live project access remains unverified. [Activation and verification guide](docs/integrations/tuya-cloud.md#temperature-and-humidity-history)

## Файлове в commit

- `database/migrations/006_device_view_preferences.sql`
- `docs/architecture/03-frontend-architecture.md`
- `docs/architecture/04-data-model.md`
- `docs/integrations/tuya-cloud.md`
- `src/backend/HomeAutomation.Api/DevicePreferenceEndpoints.cs`
- `src/backend/HomeAutomation.Api/MonitoringEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/TuyaEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/DeviceViewPreferences.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/SensorHistoryReader.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/TelemetryWriter.cs`

Пълен списък: `git show --name-only 9a832ce2e942`.

Ръчни команди и отворени въпроси: виж финалното резюме.
