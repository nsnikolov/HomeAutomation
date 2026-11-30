# eWeLink OAuth — Automatic Backend Completion and Token Exchange Diagnostics

- Промпт: [`0024-ewelink-automatic-oauth-completion.md`](../docs/prompts/0024-ewelink-automatic-oauth-completion.md)
- Дата и час: 2026-11-23 10:52:20 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `1db5935368d2` (2026-11-23 10:52:09, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

eWeLink OAuth now completes automatically on callback. The backend validates and consumes the pending consent, rechecks the original operator’s property access, and stores tokens encrypted only after a successful exchange. The **Finish connecting** button is gone. The Strict session cookie and CSRF checks remain in place.

The earlier `409 rejected` cannot be diagnosed conclusively. The exchange request matches CoolKit’s documented contract, and its 30-second code lifetime makes expiry plausible. If the next operator-initiated attempt fails, the backend log will report the upstream HTTP status and numeric CoolKit error when available. No live OAuth requests were made. [CoolKit OAuth documentation](https://github.[REDACTED].0.md)

Both builds passed. Backend tests recorded 107 passes and 3 opt-in MySQL skips. All 21 frontend tests passed. Mocked tests verified automatic completion, replay protection, and that a rejected exchange leaves stored tokens untouched.

Committed locally as `1db5935`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Api/EwelinkEndpoints.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkService.cs`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `src/backend/HomeAutomation.Infrastructure/HomeAutomation.Infrastructure.csproj`
- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/EwelinkPanel.tsx`
- `src/frontend/home-automation-web/src/shared/api.ts`
- `tests/HomeAutomation.IntegrationTests/ApiTests.cs`
- `tests/HomeAutomation.UnitTests/EwelinkTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
