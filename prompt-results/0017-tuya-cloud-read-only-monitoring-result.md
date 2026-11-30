# Milestone 5A — Smart Life / Tuya Cloud Integration

- Промпт: [`0017-tuya-cloud-read-only-monitoring.md`](../docs/prompts/0017-tuya-cloud-read-only-monitoring.md)
- Дата и час: 2026-11-22 22:23:33 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `8345e74f95f7` (2026-11-22 22:23:23, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 5A is committed locally as `8345e74`. The working tree is clean.

The new **Smart Life / Tuya** panel supports signed regional Cloud API requests, project token renewal, device discovery, and property and room assignment. It displays read-only relay channels, temperature, humidity, battery percentage, and electrical measurements when the device specification supplies the required type, unit, and scale. Stale and undated readings are labeled separately.

**Verification:** The .NET Release and frontend production builds passed, along with **99 backend tests and 15 frontend tests**. Tuya tests used mocked responses. No live device calls were made, and migration `005` was left unapplied.

To activate the integration, link the Smart Life account by QR code in the Tuya project, confirm the region and API subscriptions, apply migration `005` with the scoped migration account, and configure the project credentials and linked UID in .NET User Secrets. Restart the backend and review discovery before assigning devices. [Setup commands and verification checklist](docs/integrations/tuya-cloud.md#connect-an-approved-project)

Live verification still needs to confirm the project’s entitlement, pagination behavior, and the installed devices’ datapoint metadata and reporting cadence. Check the trial expiry and quota in the project portal before relying on Cloud monitoring. [Tuya pricing and service limits](https://developer.tuya.com/en/docs/iot/membership-service?[REDACTED])

## Файлове в commit

- `database/migrations/005_tuya_cloud.sql`
- `docs/architecture/05-integrations.md`
- `docs/integrations/tuya-cloud.md`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/TuyaEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MonitoringReader.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/TelemetryWriter.cs`
- `src/backend/HomeAutomation.Infrastructure/Tuya/TuyaClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Tuya/TuyaMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Tuya/TuyaService.cs`
- `src/backend/HomeAutomation.Infrastructure/Tuya/TuyaStore.cs`

Пълен списък: `git show --name-only 8345e74f95f7`.

Ръчни команди и отворени въпроси: виж финалното резюме.
