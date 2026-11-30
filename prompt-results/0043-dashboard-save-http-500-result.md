# Fix Dashboard Configuration Save — HTTP 500

- Промпт: [`0043-dashboard-save-http-500.md`](../docs/prompts/0043-dashboard-save-http-500.md)
- Дата и час: 2026-11-24 16:14:16 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `38970ca3b50d` (2026-11-24 16:14:10, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**The HTTP 500 came from MySQL error 1142.** The dashboard save replaces the property’s layout in one transaction, and MySQL denied `DELETE` on `dashboard_groups`. I reproduced the failure and verified that the Bulgarian title `СТЪРГЕЛ` and the mixed Daikin/Tuya widget save correctly with one table-scoped grant.

**To unblock the live save**, have a MySQL administrator run this for the verified runtime account, then retry **Save dashboard** in the open editor:

```sql
GRANT DELETE ON homeautomation.dashboard_groups TO 'home_runtime'@'127.0.0.1';
```

The live grant is still pending. Property authorization remains in effect. The API now reports missing storage permissions as HTTP 503 and invalid configurations as HTTP 400 with a clear reason. Failed saves keep the draft open. [Setup guide](../README.md#configurable-monitoring-dashboard)

Both builds passed, along with 163 backend tests and 39 frontend tests. Nine unrelated opt-in tests were skipped. Committed locally as `38970ca` without pushing.

## Файлове в commit

- `README.md`
- `database/windows-setup.example.sql`
- `src/backend/HomeAutomation.Api/MonitoringDashboardEndpoints.cs`
- `src/frontend/home-automation-web/src/features/Dashboard.test.tsx`
- `src/frontend/home-automation-web/src/features/DashboardEditor.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
