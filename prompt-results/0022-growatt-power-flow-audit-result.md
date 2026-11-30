# Growatt — Power Flow Monitoring and Available Telemetry Audit

- Промпт: [`0022-growatt-power-flow-audit.md`](../docs/prompts/0022-growatt-power-flow-audit.md)
- Дата и час: 2026-11-23 08:55:45 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `4af836a25768` (2026-11-23 08:55:35, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The Growatt cards now show **Load/output power** and **PV input power** separately for Master and Slave. Grid import and battery charge/discharge show **Unavailable**. AC charging power remains visible as a separate measurement.

The read-only MySQL audit confirmed AC output, PV power, general PV voltage, AC charging power, and warnings for both inverters. It also confirmed shared battery voltage and SOC from the configured Master source. There were no stored PV1, grid import, or signed battery power readings. The stored data cannot establish whether the live SPF responses contain unmapped current, temperature, or daily energy fields. [Telemetry inventory](../docs/integrations/growatt.md:47)

Both builds passed. Backend tests recorded 104 passes and 3 opt-in MySQL skips. All 20 frontend tests passed. The audit made zero additional Growatt API calls.

Committed locally as `4af836a`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/growatt.md`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `src/frontend/home-automation-web/src/styles.css`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
