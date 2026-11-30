# Home Automation — Daikin ONECTA OAuth Callback Investigation and Fix

- Промпт: [`0010-daikin-oauth-callback.md`](../docs/prompts/0010-daikin-oauth-callback.md)
- Дата и час: 2026-11-22 12:18:27 (Europe/Sofia)
- Инструмент: Codex
- Статус: частично
- Свързани commit-и (общ архивен commit): `584703847895` (2026-11-22 12:30:25, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

The HTTPS callback reaches Home Automation. A request without OAuth state returned the expected HTTP 400. The existing logs did not contain a real callback attempt, so the original failure stage remains unconfirmed.

I fixed a local bug that dropped **Finish connecting** when the user had to sign in again. I also added callback diagnostics that log only a fixed reason, plus a regression test for the successful redirect.

`git diff --check` passed. Automatic approval review hit its usage limit before the backend and frontend checks could run, so the changes are unverified and the running backend has not been restarted.

The findings and resume steps are saved in the [callback investigation record](../docs/prompts/0010-daikin-oauth-callback.md). The next useful evidence is whether the real attempt stopped on Daikin’s page, returned a callback HTTP 400, or failed after **Finish connecting**. The stage or status is enough.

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
