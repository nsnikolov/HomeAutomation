# Dashboard — Fix Freshness Thresholds and Add Compact/Detailed Toggle

- Промпт: [`0044-dashboard-freshness-and-view-toggle.md`](../docs/prompts/0044-dashboard-freshness-and-view-toggle.md)
- Дата и час: 2026-11-24 18:06:45 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `6ee6bfb4e3e3` (2026-11-24 18:06:39, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The Tuya reading was **76 minutes old** and already classified as stale. Its blue-tinted slate color made it look like the 5–60 minute tier. Stale readings now use neutral gray. Freshness uses each reading’s absolute observation time, and the tooltip shows the original timestamp and its source.

The Dashboard header now has **Compact** and **Detailed** buttons. They temporarily switch all widgets without reloading, fetching data, or changing expansion state. Select the active mode again to restore each widget’s saved mode.

Verified the 5- and 60-minute boundaries and replayed actual saved Daikin and Tuya readings in Chrome on desktop and mobile. The frontend build and all **40 tests** passed.

Committed locally as `6ee6bfb`. No push.

## Файлове в commit

- `README.md`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.tsx`
- `src/frontend/home-automation-web/src/features/DashboardWidgets.tsx`
- `src/frontend/home-automation-web/src/styles.css`

Ръчни команди и отворени въпроси: виж финалното резюме.
