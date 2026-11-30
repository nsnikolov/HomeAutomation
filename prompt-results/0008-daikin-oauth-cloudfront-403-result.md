# Daikin ONECTA OAuth — Diagnose CloudFront 403

- Промпт: [`0008-daikin-oauth-cloudfront-403.md`](../docs/prompts/0008-daikin-oauth-cloudfront-403.md)
- Дата и час: 2026-11-21 23:46:31 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и (общ архивен commit): `584703847895` (2026-11-22 12:30:25, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

**The loopback hostname in `redirect_uri` is the most likely cause of the CloudFront 403.** I held all other OAuth parameters constant with a synthetic client. HTTP and HTTPS callbacks on `localhost` returned 403, as did HTTPS on `127.0.0.1`. Both HTTP and HTTPS callbacks on a named host returned 302 to Daikin’s login proxy. This isolates the hostname at the initial rejection point. The 302 does not establish that Daikin accepts plain HTTP through the full flow. [Community client findings](https://github.[REDACTED]#pre-requisites)

The URL builder uses `/v1/oidc/authorize`, `response_type=code`, the exact configured redirect URI, browser-bound `state`, and scopes `openid onecta:basic.integration offline_access`. With PKCE enabled, it sends the S256 challenge and uses the stored verifier during code exchange. The named HTTPS probe cleared the initial rejection with S256 present. Daikin’s official specification required portal sign-in, so full S256 support for the registered app remains unverified. **Keep PKCE enabled.** [Daikin developer documentation](https://developer.cloud.daikineurope.com/docs/b0dffcaa-7b51-428a-bdff-a7c8a64195c0/getting_started) · [Maintained client scopes](https://github.com/jwillemsen/daikin_onecta/blob/master/custom_components/daikin_onecta/config_flow.py)

**Exact changes to try:**

1. Register a named HTTPS callback on the existing Daikin app, such as `https://ha-dev.example.net:5443/api/v1/daikin/callback`, using a hostname you control. Set `Daikin:RedirectUri` to that exact URI.
2. Serve React and the API from that same HTTPS origin with a browser-trusted certificate. For same-machine development, the hostname can resolve locally to `127.0.0.1` while Kestrel listens only on loopback.
3. Open the new origin, sign in there, and start and finish ONECTA connection in the same browser. This preserves the correlation cookie and local session. [Windows setup commands](../docs/integrations/daikin-onecta.md#one-https-origin-on-windows)

If the registered app still returns 403 before login, give Daikin support the UTC time, CloudFront Request ID, endpoint path, and callback URI. Keep the full authorization URL and OAuth values out of the report. [AWS CloudFront 403 guidance](https://docs.aws.amazon.[REDACTED].html)

The Release build and all **39 backend tests** passed. A temporary named HTTPS instance served the React route and rejected an unbound callback. The documentation, prompt archive, and regression tests are **uncommitted** pending the live retry.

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

Ръчни команди и отворени въпроси: виж финалното резюме.
