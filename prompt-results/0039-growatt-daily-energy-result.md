# HomeAutomation — Growatt Daily Energy Statistics (MVP)

- Промпт: [`0039-growatt-daily-energy.md`](../docs/prompts/0039-growatt-daily-energy.md)
- Дата и час: 2026-11-24 11:10:09 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `1d91ed9dd7e7` (2026-11-24 11:09:56, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Added **Energy today** to the Growatt Master and Slave cards. A normal `queryLastData` poll confirmed three counters on both inverters, and MySQL returned all six fresh readings.

| Daily metric | Growatt field |
| --- | --- |
| PV generation | `epvToday` |
| Inverter output energy | `eopDischrToday` |
| Battery discharge through the inverter | `eBatDisChargeToday` |

Daily battery charge and total AC input energy remain unavailable because the reported counters do not establish those totals. The dashboard keeps the inverter values separate to avoid double-counting the shared battery. It preserves valid zero readings, marks stale values, and rolls over at midnight in Europe/Sofia. Polling and database schema stayed the same. [Growatt daily energy documentation](../docs/integrations/growatt.md)

Renamed **AC input power** to **Import from grid**. The reading measures AC input at each inverter after the transfer switch.

Both builds passed. **161 backend tests and 34 frontend tests passed**, with seven opt-in database tests skipped. The local backend is healthy. The prompt was archived, and commit `1d91ed9` was made locally without pushing.

## Файлове в commit

- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MonitoringReader.cs`
- `src/frontend/home-automation-web/src/features/Devices.tsx`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
