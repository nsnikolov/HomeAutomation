# Growatt SPF 5000 ES — Fix PV Display and Missing Power Metrics

- Промпт: [`0037-growatt-pv-and-power-metrics.md`](../docs/prompts/0037-growatt-pv-and-power-metrics.md)
- Дата и час: 2026-11-23 22:04:33 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `c3c314165d18` (2026-11-23 22:04:16, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Committed locally as `c3c3141`. Both inverter cards now show one **PV1 voltage** row, using `vpv` when a fresh dedicated `vpv1` reading is unavailable. Nighttime **0 V** displays correctly, and PV input power still comes from `ppv`. The Current row was removed because `ipv` stayed at zero during generation.

- **AC input power** uses `pAcInPut` in watts. This is the input reported by each inverter behind the ATS. Utility-side grid import remains unavailable because the readings cannot identify the upstream source or establish a site total. [Growatt storage field reference](https://www.showdoc.com.cn/2540838290984246/11292918042831939)
- **Battery charge/discharge** uses signed `pBat`. Live V4 history confirmed negative values during charging and positive values during discharge. Zero displays as **Idle · 0 W**. The two inverter readings are displayed separately, and shared battery net power remains unavailable. `pCharge` and `pDischarge` stayed at zero throughout the audit. [Field audit and diagnostics](../docs/integrations/growatt.md:47)

Both power fields were verified in live V4 history. Their presence in the scheduled latest response remains unverified. `Growatt:TelemetryDiagnostics` can confirm it on the next normal poll without adding requests.

Both builds passed. Backend tests passed 158 with seven opt-in database tests skipped, and all 34 frontend tests passed. No inverter commands were sent.

## Файлове в commit

- `docs/integrations/growatt.md`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattCloudSource.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattMapper.cs`
- `src/backend/HomeAutomation.Infrastructure/Growatt/GrowattOptions.cs`
- `src/frontend/home-automation-web/src/features/Devices.tsx`
- `src/frontend/home-automation-web/src/features/GrowattPanel.tsx`
- `src/frontend/home-automation-web/src/features/Monitoring.test.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/GrowattCloudTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
