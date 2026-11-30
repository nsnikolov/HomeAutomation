# Diagnose Missing Growatt AC Input and Battery Power

- Промпт: [`0038-growatt-latest-power-diagnosis.md`](../docs/prompts/0038-growatt-latest-power-diagnosis.md)
- Дата и час: 2026-11-24 09:17:02 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `3cfe64d5e5dd` (2026-11-24 09:16:49, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**The readings showed Unavailable because the updated backend had yet to complete a successful Growatt poll.** The first attempt was throttled and backed off for ten minutes. The next scheduled `queryLastData` response contained numeric `pAcInPut` and `pBat` for both inverters. MySQL stored both, and the dashboard reader returned **0 W AC input** and **discharging battery power** for Master and Slave. The reader correctly marked them stale after 15 minutes. [Diagnosis and timestamps](../docs/integrations/growatt.md:85)

The restart occurred 92 seconds after the previous stored poll, within Growatt’s five-minute limit. The original log recorded throttling but omitted the exact HTTP status and provider code. New diagnostics capture those details when available and distinguish absent, null, zero, and invalid readings. [Growatt error codes](https://www.showdoc.com.cn/2540838290984246/11292913883034530)

A separate history request returned the same source timestamps as the recovered latest poll. The scheduled endpoint supplies both fields, so no recurring history requests were added.

Both builds passed. Backend tests passed 159 with seven opt-in database tests skipped, and all 34 frontend tests passed on the serial rerun. Committed locally as `3cfe64d`. No inverter commands were sent.

## Файлове в commit

- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Api/GrowattWorker.cs`
- `src/backend/HomeAutomation.Application/Growatt.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattPoller.cs`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`
- `tests/HomeAutomation.UnitTests/GrowattTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
