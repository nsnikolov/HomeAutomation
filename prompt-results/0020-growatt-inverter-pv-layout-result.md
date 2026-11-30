# Growatt UI — Side-by-Side Inverters and PV Monitoring

- Промпт: [`0020-growatt-inverter-pv-layout.md`](../docs/prompts/0020-growatt-inverter-pv-layout.md)
- Дата и час: 2026-11-23 00:26:17 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `24794f6ca304` (2026-11-23 00:26:12, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Committed the Growatt UI update as `24794f6`. The working tree is clean.

Master and Slave now sit side by side in equal-width columns on desktop and stack on narrow screens. Drag-and-drop ordering, status indicators, and the Solar Installation summary are preserved.

Each inverter highlights reported PV voltage and power and distinguishes active generation from voltage presence and stale data. The current Growatt mapping supplies neither PV current nor per-string readings, so current is shown as unavailable.

The production build and all 20 frontend tests passed. A Chrome layout fixture verified both screen widths. No Growatt API calls were made, and polling and inverter configuration were unchanged.

## Файлове в commit

- `src/frontend/home-automation-web/src/features/DeviceCardOrder.tsx`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `src/frontend/home-automation-web/src/styles.css`

Ръчни команди и отворени въпроси: виж финалното резюме.
