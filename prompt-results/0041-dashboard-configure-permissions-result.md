# Investigate missing Configure dashboard action

- Промпт: [`0041-dashboard-configure-permissions.md`](../docs/prompts/0041-dashboard-configure-permissions.md)
- Дата и час: 2026-11-24 15:31:07 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `dd63180f59ab` (2026-11-24 15:31:03, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**Configure dashboard is hidden because your account is a Viewer for Countryside House.** Migration 011 is applied, and the backend returned `canEdit: false` for property 1’s only member. The UI is behaving as intended.

Regression tests confirmed that Owner, Admin, and Operator can edit the dashboard and that Viewer remains read-only. No account roles or authorization rules changed. To configure this property, use an account with one of those editor roles. [Dashboard setup](../README.md#configurable-monitoring-dashboard)

Two backend tests, six frontend tests, and the frontend build passed. Committed locally as `dd63180` without pushing.

## Файлове в commit

- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `tests/HomeAutomation.UnitTests/DashboardMySqlTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
