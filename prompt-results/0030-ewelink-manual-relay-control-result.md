# Milestone 4E — eWeLink Relay ON/OFF Control

- Промпт: [`0030-ewelink-manual-relay-control.md`](../docs/prompts/0030-ewelink-manual-relay-control.md)
- Дата и час: 2026-11-23 14:31:03 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `c87eddc337a9` (2026-11-23 14:30:52, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented manual **ON/OFF** control for verified, assigned **PSF-X67 (UIID 32)** relays. Writes default off and require both global enablement and per-device opt-in by stable internal ID. **Inverter In** and **Inverter out** require confirmation for every command, even after renaming. The **THR320D** remains read-only because its exact write protocol could not be verified. [CoolKit device status API](https://github.[REDACTED].0.md#update-the-status-of-a-device-or-group)

Commands are audited and confirmed only when readback matches the requested state. An ambiguous result blocks further writes until a normal poll observes the relay again. Apply migration 008 before enabling writes. [Operator setup](../docs/integrations/ewelink-cloud.md:54)

Both builds passed. **131 backend tests passed**, with 3 opt-in Tuya skips, and **28 frontend tests passed**. Mocked switching verified telemetry and audit persistence on disposable MySQL 8.0.46. No live switching was performed.

Committed locally as `c87eddc`. Nothing was pushed.

## Файлове в commit

- `database/migrations/008_ewelink_relay_commands.sql`
- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkRelayAudit.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkRelayControl.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`

Пълен списък: `git show --name-only c87eddc337a9`.

Ръчни команди и отворени въпроси: виж финалното резюме.
