# Growatt — Display PV1 Voltage

- Промпт: [`0021-growatt-pv1-voltage.md`](../docs/prompts/0021-growatt-pv1-voltage.md)
- Дата и час: 2026-11-23 08:40:21 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `efb78d4b0337` (2026-11-23 08:40:11, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The Growatt Master and Slave cards now show **PV1 voltage** separately, using each inverter’s `vpv1` reading from the existing poll. If that field is missing or invalid, the card shows **Unavailable**. General PV voltage and PV power remain visible. [Growatt OpenAPI protocol](https://www.growatt.[REDACTED].pdf)

Both builds passed. Backend tests recorded 104 passes and 3 opt-in MySQL skips. All 20 frontend tests passed. Fixtures verified the mapping for both inverters, but whether the installed SPF 5000 ES units return `vpv1` in their live response remains unverified.

Committed locally as `efb78d4`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/frontend/home-automation-web/src/features/Devices.tsx`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
