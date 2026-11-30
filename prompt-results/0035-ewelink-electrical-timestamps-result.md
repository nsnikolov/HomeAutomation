# Fix eWeLink WebSocket Electrical Timestamp Handling

- Промпт: [`0035-ewelink-electrical-timestamps.md`](../docs/prompts/0035-ewelink-electrical-timestamps.md)
- Дата и час: 2026-11-23 21:02:58 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `efc66e533ad1` (2026-11-23 21:02:49, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Fixed in local commit `efc66e5`. Authenticated PSF-X67 electrical frames without a timestamp now use the backend’s UTC receipt time. MySQL records that provenance, and the dashboard labels live readings **Server received**. Fresh provider-timestamped readings retain priority, and untimed frames cannot change relay state.

**Apply migration 010 to the local database before using the fallback.** The live schema was left unchanged. WebSocket activation, relay controls, quotas, and five-minute polling remain in place. [Migration and trace instructions](../docs/integrations/ewelink-cloud.md:42)

Both builds passed, along with 147 backend tests and all 31 frontend tests. A separate test on disposable MySQL 8.0.46 confirmed that all three electrical values persisted with explicit provenance and the relay state stayed unchanged. No physical device commands were sent.

## Файлове в commit

- `database/migrations/010_ewelink_receive_time_provenance.sql`
- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketProtocol.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkSocketWorker.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/TelemetryWriter.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`

Пълен списък: `git show --name-only efc66e533ad1`.

Ръчни команди и отворени въпроси: виж финалното резюме.
