# Milestone 2B — Activate Live Growatt Cloud Monitoring

- Промпт: [`0005-activate-live-growatt-cloud-monitoring.md`](../docs/prompts/0005-activate-live-growatt-cloud-monitoring.md)
- Дата и час: 2026-11-21 21:56:52 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `64b8fbbc3cb0` (2026-11-21 21:56:39, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Verified live Growatt Cloud access and committed the read-only V4 adapter in `64b8fbb`. **Continuous polling remains disabled** until the physical Master and Slave roles and the shared-battery source are confirmed.

- **V1** accepted the token and returned one plant. Device discovery returned HTTP 200 with Growatt code `10011` and `error_permission_denied`. [Growatt V1 protocol](https://www.growatt.[REDACTED].pdf)
- **V4** discovered two `storage` devices and returned a latest record for each. Both records carried Growatt’s offline flag at the time of the check. A one-day history request returned 287 timestamped records for one serial and zero for the other. [Latest readings](https://www.showdoc.com.cn/2540838290984246/11292915898375566) · [Daily history](https://www.showdoc.com.cn/2540838290984246/11292916133591058)

The adapter batches both inverters in one request at least five minutes apart and backs off on throttling. It maps per-inverter PV, AC input, output, mode, warnings, and faults. The nominated battery source supplies voltage and state of charge. Grid availability, grid import, whole-site demand, and signed battery power still need a confirmed measurement source. Growatt and simulator telemetry use separate MySQL series. No migration was required.

The Release build passed with zero warnings, all 31 backend and four frontend tests passed, and the frontend production build passed. Backend liveness and readiness returned HTTP 200. MySQL 8.0.46 showed fresh simulator telemetry and zero live Growatt series, so live dashboard ingestion remains unverified.

To activate polling, match each serial to its physical role in ShineServer, confirm which inverter reports the shared battery, and apply the local settings in the [Growatt setup guide](../docs/integrations/growatt.md). The token is already in User Secrets.

## Файлове в commit

- `README.md`
- `docs/architecture/05-integrations.md`
- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Api/GrowattDiscovery.cs`
- `src/backend/HomeAutomation.Api/GrowattWorker.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattOptions.cs`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
