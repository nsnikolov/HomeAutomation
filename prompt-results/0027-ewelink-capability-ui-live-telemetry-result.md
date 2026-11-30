# Milestone 4C — eWeLink Capability-Based UI and Live Telemetry Fix

- Промпт: [`0027-ewelink-capability-ui-live-telemetry.md`](../docs/prompts/0027-ewelink-capability-ui-live-telemetry.md)
- Дата и час: 2026-11-23 11:47:32 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `65abf2b8f88d` (2026-11-23 11:47:20, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

eWeLink cards now show only supported capabilities. Relay-only devices show just relay status, and supported measurements distinguish **Unavailable** from **Last known**.

Existing poll snapshots confirmed these readings:

| Device | Confirmed capabilities |
|---|---|
| THR320D | Relay, **12.9 °C**, and **100% relative humidity** |
| All five PSF-X67 devices | Relay, active power in W, voltage in V, and current in A |

Daily and cumulative energy rows are hidden because no supported counter was verified. **Thermostat Bidon** is still missing from the partial inventory. The stored data cannot distinguish a provider omission from a rejected row. The expanded `Ewelink:InventoryDiagnostics` can check that on the next normal poll. No extra provider requests were made. [eWeLink integration guide](../docs/integrations/ewelink-cloud.md:16)

Both builds passed. Backend tests recorded **116 passed, 4 opt-in MySQL skips**. All **23 frontend tests** passed. Committed locally as `65abf2b`. Nothing was pushed.

## Повторна проверка · 2026-11-23 11:53:39 (Europe/Sofia)

Milestone 4C is already implemented and archived in local commit `65abf2b`. I reran both builds and test suites on that commit. The working tree is clean, and nothing was pushed. [Archived prompt](../docs/prompts/0027-ewelink-capability-ui-live-telemetry.md)

The eWeLink cards show only verified capabilities. Supported rows distinguish **Unavailable** from **Last known**. Existing poll snapshots confirmed relay status, **12.9 °C**, and **100% relative humidity** for the THR320D, plus relay status, active power, voltage, and current for all five PSF-X67 devices. Energy rows stay hidden because no supported daily or cumulative counter was verified.

**Thermostat Bidon** remains missing from the partial inventory. The saved data cannot distinguish a CoolKit omission from a rejected row. `Ewelink:InventoryDiagnostics` can record that distinction on a normal poll. This rerun used saved data and test fixtures. [eWeLink integration guide](../docs/integrations/ewelink-cloud.md:16)

Both builds passed. Backend tests recorded **116 passed and 4 opt-in MySQL skips**. All **23 frontend tests** passed.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkInventoryDiagnostics.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/EwelinkTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
