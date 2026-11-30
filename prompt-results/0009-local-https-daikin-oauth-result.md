# Home Automation — Local HTTPS for Daikin OAuth

- Промпт: [`0009-local-https-daikin-oauth.md`](../docs/prompts/0009-local-https-daikin-oauth.md)
- Дата и час: 2026-11-22 00:04:28 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и (общ архивен commit): `584703847895` (2026-11-22 12:30:25, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

[Home Automation HTTPS](https://ha-dev.britishlab.org:5443/) is running and verified. Vite listens on `127.0.0.1:5443` and proxies API, health, and SignalR traffic to the backend on port 5080. The port 5173 workflow remains available.

Chrome accepted the mkcert certificate and verified live sign-in. Authenticated session and property requests returned HTTP 200. ONECTA generated the exact HTTPS callback with PKCE S256 and a secure correlation cookie. Verification stopped at the local OAuth handoff.

The mkcert CA is trusted in the current Windows user’s store, with private keys under LocalAppData. Only `Daikin:RedirectUri` changed in User Secrets. The Client ID, Client Secret, and TokenKey were verified intact. [Windows setup guide](../README.md#local-https-for-onecta-on-windows)

**Remaining Daikin Portal step**

Save this exact redirect URI on the existing Developer Portal app:

```text
https://ha-dev.britishlab.org:5443/api/v1/daikin/callback
```

Then start **Connect account** from the HTTPS origin and complete consent and **Finish connecting** in the same browser.

Both production builds passed, along with **43 backend tests and 7 frontend tests**. The HTTPS changes and earlier OAuth diagnostics are uncommitted.

## Файлове в общия commit

- `.gitignore`
- `README.md`
- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Api/DaikinEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/appsettings.Development.json`
- `src/frontend/home-automation-web/package.json`
- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/DaikinPanel.tsx`
- `src/frontend/home-automation-web/vite.config.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
- `tests/HomeAutomation.UnitTests/DaikinTests.cs`
