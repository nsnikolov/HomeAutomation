# Milestone 4A — eWeLink Cloud Discovery & Read-only Monitoring

- Промпт: [`0016-ewelink-read-only-monitoring.md`](../docs/prompts/0016-ewelink-read-only-monitoring.md)
- Дата и час: 2026-11-22 21:42:39 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `089e88e71fae` (2026-11-22 21:42:28, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 4A is committed locally as `089e88e`. The working tree is clean.

The eWeLink Cloud integration supports OAuth consent, encrypted token storage and refresh, paged device discovery, property and room assignment, and read-only reachability and single-channel relay monitoring. The new React view shows connection status, last sync, and stale readings. Existing Sonoff automation remains under eWeLink’s control.

Temperature, humidity, thermostat mode and thresholds, and multi-channel relay state remain unavailable until the installed devices’ Cloud API fields and units are verified. CoolKit documents that these parameters vary by device. [CoolKit OAuth and device API](https://github.[REDACTED].0.md)

**Verification:** Both production builds passed, along with **86 backend tests and 13 frontend tests**. Migration `004` was reviewed in the repository. Live OAuth, polling, and migration deployment remain pending.

Once the Developer account is approved:

1. Confirm the app’s regional entitlement and register the exact HTTPS callback.
2. Apply migration `004_ewelink_cloud.sql` using the scoped migration account.
3. Set `Ewelink:AppId`, `Ewelink:AppSecret`, `Ewelink:RedirectUri`, and `Ewelink:OperatorEmail` in .NET User Secrets.
4. Restart the backend, sign in on the registered HTTPS origin, and select **eWeLink Cloud → Connect account**. Review the discovered devices before assigning them to properties and rooms.

[Setup commands and verification checklist](docs/integrations/ewelink-cloud.md#connect-after-approval)

## Файлове в commit

- `database/migrations/004_ewelink_cloud.sql`
- `docs/architecture/05-integrations.md`
- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Domain/Devices.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MonitoringReader.cs`

Пълен списък: `git show --name-only 089e88e71fae`.

Ръчни команди и отворени въпроси: виж финалното резюме.
