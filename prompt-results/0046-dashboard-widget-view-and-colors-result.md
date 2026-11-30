# HomeAutomation — Improve Freshness Colors and Add Widget-Level View Toggle

- Промпт: [`0046-dashboard-widget-view-and-colors.md`](../docs/prompts/0046-dashboard-widget-view-and-colors.md)
- Дата и час: 2026-11-24 21:49:37 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `8d68b717dc77` (2026-11-24 21:49:30, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Each widget now has its own **Compact / Detailed** toggle beside its navigation link. Local choices survive telemetry refreshes and preserve group and widget expansion. Pressing a global mode resets those local choices and reapplies that mode across the dashboard.

Chrome verified these measurement colors against the `#F4F4F4` tile background:

| Freshness | Color | Contrast |
|---|---|---:|
| Fresh | `#007F36` | 4.67:1 |
| Intermediate | `#006ACA` | 4.88:1 |
| Stale | `#666666` | 5.22:1 |

The green and blue were adjusted to meet the 4.5:1 WCAG AA minimum for normal text. The proposed gray passed as-is. [W3C contrast guidance](https://www.w3.[REDACTED].html)

The frontend build and all **42 tests** passed. Chrome fixture checks covered both modes, keyboard operation, and desktop, tablet, and mobile widths.

Committed locally as `8d68b71`. No push.

## Файлове в commit

- `README.md`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.tsx`
- `src/frontend/home-automation-web/src/features/DashboardWidgets.tsx`
- `src/frontend/home-automation-web/src/styles.css`

Ръчни команди и отворени въпроси: виж финалното резюме.
