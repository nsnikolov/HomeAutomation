# Milestone 3 — Daikin ONECTA Cloud Integration

- Промпт: [`0007-daikin-onecta-cloud-integration.md`](../docs/prompts/0007-daikin-onecta-cloud-integration.md)
- Дата и час: 2026-11-21 23:14:18 (Europe/Sofia)
- Инструмент: Codex
- Статус: частично
- Свързани commit-и: `99baa50190ed` (2026-11-21 23:14:07, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented Milestone 3 and committed it locally as `99baa50`. **Live ONECTA discovery and monitoring still require developer credentials and MySQL migration 003. Physical writes are disabled by default.**

- Added backend OAuth2 with browser-bound, single-use state, S256 PKCE by default, token refresh, and AES-GCM encrypted token storage. Account management requires the configured local operator and property access.
- Added device discovery, explicit property and room assignment, and a separate **Daikin ONECTA** view. Fixture-tested readings include power, mode, indoor and outdoor temperature, setpoint, humidity, fan settings, connectivity, and freshness. Energy data and a 10 °C heating setpoint remain unverified.
- Added gated manual controls for power, mode, setpoint, and fixed fan speed. Commands validate the device’s advertised capabilities, record an audit trail, and wait for observed state before reporting success. An uncertain command blocks further commands for that device.
- Daikin publishes a sliding limit of **200 calls per day** for private apps. The worker defaults to 15-minute polling and reserves 40 calls for manual use. The detailed API catalog requires sign-in, so the OAuth and device contracts were exercised with fixtures. [Daikin Developer FAQ](https://www.daikin.eu/en_us/product-group/control-systems/daikin-developer-portal.html)

**Verification:** The .NET Release build passed with zero warnings, all **37 backend and 7 frontend tests** passed, and the React production build passed. Local smoke checks passed for health, protected routes, and rejection of an invalid OAuth callback. MySQL 8.0.46 confirmed the existing simulator and Growatt series. The runtime account lacks `CREATE`, so migration 003 remains pending.

**To connect the real account:**

1. Register a private app in the Daikin Developer Portal and register the exact callback URI. For local Vite development, use `http://localhost:5173/api/v1/daikin/callback` if the portal accepts loopback HTTP.
2. Configure the client ID, client secret, operator email, callback URI, and encryption key in backend User Secrets.
3. Apply migration 003 with the dedicated migration account and restart the backend.
4. Sign in, select a property, open **Daikin ONECTA**, and choose **Connect account**. After granting consent, choose **Finish connecting**, then assign each discovered unit to its property and room. [Full setup guide](../docs/integrations/daikin-onecta.md)

## Файлове в commit

- `README.md`
- `database/migrations/003_daikin_onecta.sql`
- `docs/architecture/05-integrations.md`
- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Api/DaikinEndpoints.cs`
- `src/backend/HomeAutomation.Api/DaikinWorker.cs`
- `src/backend/HomeAutomation.Api/HomeAutomation.Api.csproj`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/appsettings.json`
- `src/backend/HomeAutomation.Domain/Devices.cs`
- `src/backend/HomeAutomation.Domain/Telemetry.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinClient.cs`

Пълен списък: `git show --name-only 99baa50190ed`.

Ръчни команди и отворени въпроси: виж финалното резюме.
