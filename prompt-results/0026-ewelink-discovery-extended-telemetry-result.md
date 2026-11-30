# Milestone 4B — eWeLink Discovery and Extended Telemetry

- Промпт: [`0026-ewelink-discovery-extended-telemetry.md`](../docs/prompts/0026-ewelink-discovery-extended-telemetry.md)
- Дата и час: 2026-11-23 11:22:06 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `1a8d0db4e122` (2026-11-23 11:21:54, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

eWeLink discovery now checks the current home when CoolKit reports it separately from the homes list. The local inventory still contains **five PSF-X67 devices and one THR320D**. Thermostat Bidon remains unverified. CoolKit documents that brand entitlements can cause devices to be omitted, but the stored data cannot establish the cause here. [CoolKit discovery documentation](https://github.[REDACTED].0.md#get-thing-list)

The cards now display temperature, relative humidity, active power, voltage, and current when a supported protocol supplies valid readings. The mapping passed fixture tests. Availability on the installed devices still needs confirmation from a normal poll. Daily and cumulative energy display **Unavailable** because no passive counter was verified. [eWeLink integration guide](../docs/integrations/ewelink-cloud.md:16)

Enable `Ewelink:InventoryDiagnostics` for the next normal poll to check discovery counts, UIIDs, and field types. No extra live API requests or device commands were made.

Both builds passed. Backend tests recorded **113 passed, 4 opt-in MySQL skips**. All **21 frontend tests** passed. Committed locally as `1a8d0db`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkInventoryDiagnostics.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
- `tests/HomeAutomation.UnitTests/EwelinkTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
