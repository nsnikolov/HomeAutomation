# Hotfix — Tuya discovery fails with ambiguous MySQL column

- Промпт: [`0018-tuya-mysql-upsert-hotfix.md`](../docs/prompts/0018-tuya-mysql-upsert-hotfix.md)
- Дата и час: 2026-11-22 22:58:13 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `97b687739d4c` (2026-11-22 22:58:06, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Fixed the Tuya sync upsert and committed it locally as `97b6877`. The working tree is clean.

The fallback now explicitly reads `tuya_sync.last_success_utc` from the existing row. Successful syncs update it, and failed syncs preserve it while recording the failure status, provider code, and next attempt. The other Tuya store statements had no similar ambiguity.

The regression reproduced the original error on an isolated MySQL 8.0.46 instance and passed after the fix. The Release build passed without warnings, and all **100 backend tests passed**. The live schema, credentials, and other integrations were untouched. The running backend still needs a restart to load the fix.

## Файлове в commit

- `src/backend/HomeAutomation.Infrastructure/Tuya/TuyaStore.cs`
- `tests/HomeAutomation.UnitTests/TuyaMySqlTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
