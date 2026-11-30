# HomeAutomation — Compact Widget Header Icons and Brighter Green

- Промпт: [`0047-dashboard-widget-icons-and-brighter-green.md`](../docs/prompts/0047-dashboard-widget-icons-and-brighter-green.md)
- Дата и час: 2026-11-24 21:58:27 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `26accdae09d3` (2026-11-24 21:58:21, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Each widget now has one view icon beside its navigation arrow. It shows `rows-3` in Compact mode and `rows-2` in Detailed mode. Both icons are 16 px with 30 × 30 px clickable areas, tooltips, accessible labels, and visible keyboard focus. Global overrides and independent expansion still work.

Fresh values use the requested **`#00A344`**. Chrome measured **3.02:1** against `#F4F4F4`, below the 4.5:1 WCAG AA minimum for normal text. [W3C contrast guidance](https://www.w3.[REDACTED].html)

The frontend build and all **42 tests** passed. Chrome verified desktop and mobile rendering. Committed locally as `26accda` without pushing.

## Файлове в commit

- `README.md`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/DashboardWidgets.tsx`
- `src/frontend/home-automation-web/src/styles.css`

Ръчни команди и отворени въпроси: виж финалното резюме.
