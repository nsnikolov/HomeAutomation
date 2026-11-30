# HomeAutomation — Persist Dashboard Widget View State

- Промпт: [`0050-persist-dashboard-widget-view.md`](../docs/prompts/0050-persist-dashboard-widget-view.md)
- Дата и час: 2026-11-25 09:52:01 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `bd5fbd89ddd4` (2026-11-25 09:51:57, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The Dashboard now remembers each widget’s Compact or Detailed mode and its measurement expansion independently. Preferences are stored in the current browser for each account and property. New widgets start Compact with all measurements visible.

Global Compact preserves each widget’s expansion state. Global Detailed expands every widget. Both save their changes, and individual controls still work afterward. Preferences for deleted widgets are removed from storage on the next view change.

The production build and all 47 frontend tests passed. Headless Chrome verified refresh, property switching, and closing and reopening the browser with the same profile.

Archived the prompt and committed locally as `bd5fbd8`.

## Файлове в commit

- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.tsx`
- `src/frontend/home-automation-web/src/features/DashboardWidgets.tsx`
- `src/frontend/home-automation-web/src/features/dashboardWidgetViews.ts`

Ръчни команди и отворени въпроси: виж финалното резюме.
