# HomeAutomation — Milestone 5B: Configurable Dashboard Layout and Interactions

- Промпт: [`0048-configurable-dashboard-layout-and-interactions.md`](../docs/prompts/0048-configurable-dashboard-layout-and-interactions.md)
- Дата и час: 2026-11-25 08:15:34 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `17420156f32d` (2026-11-25 08:15:26, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented Milestone 5B. Visible groups show all widgets in saved order, and widgets start with every measurement visible. Global **Compact** preserves manual collapse choices, while **Detailed** expands all measurements.

The editor now saves widget width and measurement columns independently. Measurements can be reordered by drag handle or keyboard, and **Cancel** discards those changes. Each value supports automatic freshness coloring or one of six contrast-checked presets. Measurement tiles link to their own authorized source page, including when one widget mixes providers.

**Before deploying**, apply migrations `012_dashboard_widget_layout.sql` and `013_dashboard_measurement_colors.sql`. The migration account needs `ALTER` on `dashboard_widgets` and `dashboard_values`. The live database was left untouched. All required features are complete, with the optional custom hex field omitted. [Dashboard setup](../README.md#configurable-monitoring-dashboard)

Both builds passed, along with **164 backend tests** and **43 frontend tests**. Eight opt-in database tests were skipped. An isolated MySQL 8.0.46 upgrade preserved an existing dashboard, and headless Chrome verified desktop, tablet, and mobile layouts.

Prompt archived and committed locally as `1742015`. No push.

## Файлове в commit

- `README.md`
- `database/migrations/012_dashboard_widget_layout.sql`
- `database/migrations/013_dashboard_measurement_colors.sql`
- `database/windows-setup.example.sql`
- `docs/architecture/03-frontend-architecture.md`
- `docs/architecture/04-data-model.md`
- `src/backend/HomeAutomation.Api/MonitoringDashboardEndpoints.cs`
- `src/backend/HomeAutomation.Application/MonitoringDashboard.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MonitoringDashboardStore.cs`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/Dashboard.tsx`

Пълен списък: `git show --name-only 17420156f32d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
