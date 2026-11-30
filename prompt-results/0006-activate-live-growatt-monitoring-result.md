# Milestone 2C — Activate Live Growatt Monitoring

- Промпт: [`0006-activate-live-growatt-monitoring.md`](../docs/prompts/0006-activate-live-growatt-monitoring.md)
- Дата и час: 2026-11-21 22:21:36 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `524ce8b62b0d` (2026-11-21 22:21:28, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**Live Growatt polling is active locally every five minutes.** The first background poll wrote 22 Growatt samples to MySQL 8.0.46 with the browser closed. The database confirmed separate Master and Slave bindings, one shared battery, and 23 fresh simulator series. Source and receipt timestamps were stored separately.

The **Master supplies the shared battery’s SOC and voltage**. The first poll recorded **32% and 52.06 V**. Both inverters reported AC charge and bypass mode, and the Master reported 41 W of AC charging. The live view also shows per-inverter PV power and voltage, AC input and output readings, load, warnings, faults, and data freshness.

Growatt flagged both inverters offline despite sending recent readings. The dashboard shows the provider flag alongside reading freshness and highlights when Growatt reports Master online and Slave offline. Grid and ATS state, signed shared-battery power, and installation totals remain unverified. Confirm grid or ATS state independently before using the recovery hint to diagnose an outage.

**To view real data**, open [http://localhost:5173/](http://localhost:5173/), sign in, select **Countryside House**, and choose **Live Growatt** in the sidebar. **Dashboard** opens the simulator. Both local services are running. [Growatt setup and recovery guide](../docs/integrations/growatt.md)

The .NET Release build passed with zero warnings, all **31 backend and 5 frontend tests** passed, and the frontend production build passed. Chrome verified the sign-in boundary. The authenticated live view still needs a check with the provisioned viewer account.

Committed locally as `524ce8b`, including the prompt archive with inverter serials redacted.

## Файлове в commit

- `README.md`
- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Api/GrowattWorker.cs`
- `src/backend/HomeAutomation.Api/MonitoringEndpoints.cs`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/Devices.tsx`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`

Пълен списък: `git show --name-only 524ce8b62b0d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
