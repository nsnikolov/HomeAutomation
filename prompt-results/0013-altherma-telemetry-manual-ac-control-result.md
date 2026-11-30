# Milestone 3D — Daikin Altherma Telemetry and Manual AC Control

- Промпт: [`0013-altherma-telemetry-manual-ac-control.md`](../docs/prompts/0013-altherma-telemetry-manual-ac-control.md)
- Дата и час: 2026-11-22 13:20:57 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и (общ архивен commit): `88065a94466d` (2026-11-22 13:20:46, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Milestone 3D is implemented and committed locally as `88065a9`. The working tree is clean. **Physical writes remain disabled, and no device commands were sent.**

### Altherma monitoring

The Heatpump card now shows leaving-water temperature, its heating target, outdoor temperature, power, operating mode, control and setpoint modes, warning and emergency status, synchronization time, and freshness. It uses the existing MySQL telemetry storage and device binding. The 24-hour chart appears after two samples are available.

The live worker reported **40 °C leaving water, a 39 °C target, and 11 °C outdoors**, with heating selected, power on, and warning and emergency flags clear. MySQL returned one sample per water-temperature series and enforced property isolation.

ONECTA reported heating electricity in `kWh`. Bucket timing and accumulation rules remain unverified, so the arrays are excluded from telemetry and totals. The response also lacked return-water and DHW measurements, compressor and defrost status, flow rate, and delivered heat. [Altherma capability inventory](docs/integrations/daikin-altherma-capabilities.md)

### Manual AC control

Supported AC cards offer power, room target temperature, heating/cooling, and fixed fan speed according to each unit’s advertised capabilities. The UI keeps the last reported setting visible until ONECTA confirms the change. The command path checks property access, freshness, online state, allowed values, quota, and pending commands. Altherma commands are blocked in both the handler and the HTTP client.

**A supervised AC test is currently blocked.** The live AC responses lacked `lastUpdateReceived`, and the gateway timestamp’s device-observation semantics remain unverified. Once that is resolved, obtain explicit approval for one action on one AC, confirm it is assigned, online, fresh, and eligible, then start one backend with `Daikin__EnableWrites=true`. Submit the approved action once, verify the unit in person and check the audit readback, then restart with writes disabled. [Supervised test procedure](docs/integrations/daikin-onecta.md#supervised-ac-verification)

### Verification

- .NET Release and frontend production builds passed. **50 backend tests and 9 frontend tests passed.**
- Backend liveness and readiness, the HTTPS frontend, and proxied readiness returned `200`. The unauthenticated Daikin route returned `401`. The device card was exercised in frontend tests.
- Live verification used one manual read and one normal worker read. The 15-minute interval and the 200-call rolling daily budget were preserved. [Daikin developer FAQ](https://www.daikin.eu/en_us/product-group/control-systems/daikin-developer-portal.html)

## Файлове в общия commit

- `docs/integrations/daikin-altherma-capabilities.md`
- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Api/DaikinEndpoints.cs`
- `src/backend/HomeAutomation.Domain/Devices.cs`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/TelemetryWriter.cs`
- `src/frontend/home-automation-web/src/features/DaikinPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/DaikinPanel.tsx`

Пълен списък: `git show --name-only 88065a94466d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
