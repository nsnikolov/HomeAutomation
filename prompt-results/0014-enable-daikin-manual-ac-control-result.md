# Milestone 3E — Enable Daikin ONECTA Manual AC Control

- Промпт: [`0014-enable-daikin-manual-ac-control.md`](../docs/prompts/0014-enable-daikin-manual-ac-control.md)
- Дата и час: 2026-11-22 14:39:32 (Europe/Sofia)
- Инструмент: Codex
- Статус: частично
- Свързани commit-и: `0bc2546b600e` (2026-11-22 14:39:22, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 3E is ready for a supervised AC test and committed locally as `0bc2546`. The running backend has **physical writes disabled**. The live command audit is empty, and Altherma remains read-only.

### Freshness and eligible controls

Manual AC commands require an authenticated ONECTA response received within the last **two minutes**, explicit online status, property access, and a currently advertised writable capability. The backend reuses an eligible response or performs one account-wide preflight. A valid device timestamp must still pass the existing freshness check. When it is absent, the backend uses response receipt time for interactive commands only. Gateway time remains metadata.

The live read found four assigned ACs advertising **power, heating/cooling, and fixed fan speed**. **Sturgel Big Room** and **Sturgel Small room 2** also advertise Celsius temperature control. **Sturgel Kitchen** advertises a writable range and increment with no unit, so its temperature control stays disabled.

### Request use and verification

Temperature edits stay local until **Apply target**. Power OFF has no coalescing delay. A changed setting takes one PATCH, with zero preflight GETs when the existing response qualifies and normally one otherwise. An already-reported setting costs zero PATCHes. A later scheduled GET can confirm multiple devices, and an ambiguous PATCH is never retried automatically. Batch writes remain unverified because the detailed contract requires an authenticated Developer Portal session. [ONECTA quota and request costs](docs/integrations/daikin-onecta.md#request-cost)

Both production builds passed, along with **55 backend tests and 9 frontend tests**. HTTPS readiness passed, and MySQL stored separate response receipt timestamps for all eight Daikin devices.

### Supervised test

1. With writes off, choose one assigned AC and verify its current setting, reachability, capability, and available quota. For temperature, choose one supported neighboring value on either eligible room AC.
2. Obtain explicit approval for the **exact device and action**. Stop the current backend and start one local backend with the process-scoped `Daikin__EnableWrites=true` override.
3. Submit once. Observe the unit in person and wait for ONECTA readback to confirm the audit outcome. Check the request log, then restart with writes disabled. [Exact PowerShell commands and verification steps](docs/integrations/daikin-onecta.md#supervised-ac-verification)

## Файлове в commit

- `docs/architecture/05-integrations.md`
- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Api/DaikinEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinOptions.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs`
- `src/frontend/home-automation-web/src/features/DaikinPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/DaikinPanel.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/DaikinTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
