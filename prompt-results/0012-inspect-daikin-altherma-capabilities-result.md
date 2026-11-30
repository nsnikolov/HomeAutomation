# Daikin Altherma — Inspect Complete ONECTA API Capabilities

- Промпт: [`0012-inspect-daikin-altherma-capabilities.md`](../docs/prompts/0012-inspect-daikin-altherma-capabilities.md)
- Дата и час: 2026-11-22 12:56:33 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и (общ архивен commit): `88065a94466d` (2026-11-22 13:20:46, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Created the [Daikin Altherma capability inventory](../docs/integrations/daikin-altherma-capabilities.md) from one quota-accounted ONECTA GET. The response matched Heatpump’s saved gateway and main-zone IDs.

The most useful unmapped readings are **leaving-water temperature (40 °C)** and the **heating water target (39 °C)**. ONECTA advertised a 28–60 °C target range in 1 °C steps. Control mode, setpoint mode, warning and emergency flags, and three heating electrical energy arrays were also available. The energy unit field was present, but the sanitizer omitted its literal value. Bucket timing remains unverified.

This response contained no DHW point, return-water temperature, compressor state, defrost status, or flow rate. The inventory distinguishes observed readings from advertised write capabilities.

Only documentation and prompt history changed. The changes are uncommitted.

## Файлове в общия commit

- `docs/integrations/daikin-altherma-capabilities.md`
- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Api/DaikinEndpoints.cs`
- `src/backend/HomeAutomation.Domain/Devices.cs`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/TelemetryWriter.cs`
- `src/frontend/home-automation-web/src/features/DaikinPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/DaikinPanel.tsx`

Пълен списък: `git show --name-only 88065a94466d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
