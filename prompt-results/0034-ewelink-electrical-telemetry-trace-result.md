# Investigate Milestone 4H live electrical telemetry

- Промпт: [`0034-ewelink-electrical-telemetry-trace.md`](../docs/prompts/0034-ewelink-electrical-telemetry-trace.md)
- Дата и час: 2026-11-23 20:38:52 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `dc6e53f7134c` (2026-11-23 20:38:40, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

All five PSF-X67 meters are correctly bound to their assigned property. A read-only MySQL audit found zero persisted eWeLink electrical samples, which places the observed failure upstream of SignalR and React.

I fixed a timestamp bug that could discard valid WebSocket readings when they arrived near an HTTP sync. Electrical readings now use their own per-field provider timestamps for ordering and deduplication. Relay safety, API limits, and five-minute HTTP polling are unchanged.

**Still unverified:** whether CoolKit sends electrical frames after acknowledging `uiActive` on this account. The running backend predates the trace. To capture that evidence, restart it with `Ewelink__WebSocketDiagnostics=true` and open the eWeLink page with `?ewelinkDiagnostics=1`. The trace shows sanitized counts from incoming frames through browser rendering. [Trace setup and counter guide](../docs/integrations/ewelink-cloud.md:60)

Both builds passed. Backend tests passed 144 with seven opt-in MySQL tests skipped, and all 31 frontend tests passed. No live relay commands were sent. Committed locally as `dc6e53f`.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkLiveNotifier.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketProtocol.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketTrace.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketWorker.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/live.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
- `tests/HomeAutomation.UnitTests/EwelinkSocketTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
