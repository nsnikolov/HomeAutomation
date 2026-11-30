# Daikin ONECTA — Debounced Command Confirmation

- Промпт: [`0015-daikin-debounced-command-confirmation.md`](../docs/prompts/0015-daikin-debounced-command-confirmation.md)
- Дата и час: 2026-11-22 21:09:06 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `05298c821e44` (2026-11-22 21:09:00, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented and committed as `05298c8`. The working tree is clean.

ONECTA now schedules one account-wide confirmation GET **30 seconds after the latest accepted PATCH**. Regular polling stays at 15 minutes and cancels the extra GET if it confirms the whole batch first. Partial matches confirm only the matching commands. Quota exhaustion or a failed read leaves unresolved commands for normal polling.

Other ACs and independent controls on the same AC can proceed after PATCH acceptance. Conflicting commands remain blocked, ambiguous outcomes block that AC, and PATCHes are never retried automatically. Altherma remains read-only.

Both builds passed, along with **67 backend tests, 11 frontend tests**, and read-only MySQL checks. The operator’s write configuration was preserved. No physical commands were sent, and the running backend still needs a restart to load the change. [Daikin confirmation guide](docs/integrations/daikin-onecta.md#debounced-readback)

## Файлове в commit

- `docs/integrations/daikin-onecta.md`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinConfirmationWorker.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinService.cs`
- `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinStore.cs`
- `src/frontend/home-automation-web/src/features/DaikinPanel.test.tsx`
- `src/frontend/home-automation-web/src/features/DaikinPanel.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.UnitTests/DaikinConfirmationTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
