# eWeLink OAuth — Diagnose HTTP 401 on Callback

- Промпт: [`0023-ewelink-oauth-callback-401.md`](../docs/prompts/0023-ewelink-oauth-callback-401.md)
- Дата и час: 2026-11-23 10:26:02 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `fb7b5556289b` (2026-11-23 10:25:53, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

ASP.NET Core returned HTTP 401 before the eWeLink callback handler ran. The browser omitted the `SameSite=Strict` application session cookie on the cross-site redirect, and the callback required that session. The HTTPS proxy needed no changes. [ASP.NET Core SameSite guidance](https://learn.microsoft.com/aspnet/core/security/anti-request-forgery?[REDACTED])

The callback now validates the registered HTTPS origin, OAuth state, and browser correlation cookie before returning to the eWeLink page. **Finish connecting** performs the exchange through a same-site POST that checks the original operator, property access, and CSRF token. The grant is single-use, and the existing encrypted token storage is unchanged.

The .NET Release and frontend builds passed. Backend tests recorded 104 passes and 3 opt-in MySQL skips. All 21 frontend tests passed. The callback regression simulated the cross-site cookie behavior. No live OAuth requests were sent.

Committed locally as `fb7b555`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
