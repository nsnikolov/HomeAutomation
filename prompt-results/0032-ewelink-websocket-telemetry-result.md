# Milestone 4G — Real-Time eWeLink Telemetry via WebSocket

- Промпт: [`0032-ewelink-websocket-telemetry.md`](../docs/prompts/0032-ewelink-websocket-telemetry.md)
- Дата и час: 2026-11-23 15:38:09 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `95571406e6f4` (2026-11-23 15:37:57, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented passive eWeLink WebSocket telemetry in local commit `9557140`. The opt-in listener uses one connection for the linked account, persists timestamped device reports, and updates the matching property’s cards through SignalR. Five-minute HTTP polling, Force Refresh, and relay command readback remain in place.

**Live verification:** CoolKit accepted the existing APPID and OAuth grant. The 70-second probe received zero eligible PSF-X67 electrical reports and zero eligible THR320D temperature reports, so live measurement delivery remains unverified. CoolKit documents that UIID 32 electrical reporting depends on an activation command. The listener only receives passive reports, and the probe sent no device commands. [CoolKit UIID protocol](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md#uiid32-power-detection-plug-overload-alarm)

**Tests:** Both builds passed. Backend tests passed 138 with seven opt-in MySQL tests skipped. All 30 frontend tests passed. No migration is required.

To enable the listener, set `Ewelink:EnableWebSocket` to `true` in .NET User Secrets and restart the backend. It uses the account key from the next successful sync. [Setup and troubleshooting](../docs/integrations/ewelink-cloud.md:30) · [Prompt archive](../docs/prompts/0032-ewelink-websocket-telemetry.md)

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkLiveNotifier.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkRelayControl.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketProtocol.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketWorker.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/live.ts`

Пълен списък: `git show --name-only 95571406e6f4`.

Ръчни команди и отворени въпроси: виж финалното резюме.
