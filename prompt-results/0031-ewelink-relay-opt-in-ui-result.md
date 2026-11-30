# eWeLink per-device relay enablement

- Промпт: [`0031-ewelink-relay-opt-in-ui.md`](../docs/prompts/0031-ewelink-relay-opt-in-ui.md)
- Дата и час: 2026-11-23 15:07:53 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `79574c742d33` (2026-11-23 15:04:21, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 4E required a separate `Ewelink:RelayWriteDevices` opt-in for each device, but the UI had no way to set it. All five assigned PSF-X67 devices had verified UIID 32 relay metadata, and no per-device opt-ins were configured locally.

Operators can now choose **Enable relay controls** on each eligible card. That saves the preference by stable device ID and reveals ON/OFF. Inverter In and Inverter Out still require confirmation for every command. Auditing and readback remain in place, and the THR320D remains read-only.

**To activate:** Apply migration 009, restart the backend, then enable the desired devices from their cards. [Operator guide](../docs/integrations/ewelink-cloud.md:54)

Both builds passed. **131 backend tests passed**, with 3 opt-in Tuya skips, and **29 frontend tests passed**. Preference persistence was verified on disposable MySQL 8.0.46. No live migration or device commands were performed.

Committed locally as `79574c7`. Nothing was pushed.

## Файлове в commit

- `database/migrations/009_ewelink_relay_preferences.sql`
- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkRelayControl.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`

Пълен списък: `git show --name-only 79574c742d33`.

Ръчни команди и отворени въпроси: виж финалното резюме.
