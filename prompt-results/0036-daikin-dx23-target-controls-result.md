# Investigate missing Daikin target temperature controls for dx23 devices

- Промпт: [`0036-daikin-dx23-target-controls.md`](../docs/prompts/0036-daikin-dx23-target-controls.md)
- Дата и час: 2026-11-23 21:18:27 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `2a9ed5def51c` (2026-11-23 21:18:16, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Fixed the missing dx23 temperature controls in local commit `2a9ed5d`. A live, read-only ONECTA request confirmed that dx23 and dx4 use the same writable room-temperature path. The dx23 responses omitted the unit field, so the app withheld the controls. A dx4 gateway reported the same ranges with an explicit Celsius unit, supporting a fallback limited to the verified dx23 profiles. [Capability comparison](../docs/integrations/daikin-onecta.md:123)

After the updated backend’s next Daikin sync, Sturgel Kitchen and Room 1 should show **+/−** and **Apply target**. Their ranges are **10–30 °C for heating** and **18–32 °C for cooling**, in **0.5 °C steps**.

Both builds passed. Backend tests passed 157 with seven opt-in database tests skipped, and all 33 frontend tests passed. Tests covered both models, range limits, and mocked command readback. No live device commands were sent.

## Файлове в commit

- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinMapping.cs`
- `src/frontend/home-automation-web/src/features/DaikinPanel.test.tsx`
- `tests/HomeAutomation.UnitTests/DaikinTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
