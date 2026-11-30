# Hotfix — eWeLink OAuth Token Persistence SQL Error

- Промпт: [`0025-ewelink-token-persistence-sql-hotfix.md`](../docs/prompts/0025-ewelink-token-persistence-sql-hotfix.md)
- Дата и час: 2026-11-23 11:03:33 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `eb528a852909` (2026-11-23 11:03:23, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Fixed the eWeLink token upsert by qualifying the existing row’s `owner_id`, `token_envelope`, and `status` references. The other `EwelinkStore` statements had no equivalent ambiguity. Migration 004 and OAuth security were unchanged.

The new regression reproduced the original error on isolated MySQL 8.0.46. After the fix, it verified encrypted token readback, rotation, disconnect and reconnect, and that a different owner cannot change the token or status.

The .NET Release build passed with zero warnings. Backend tests recorded **108 passed**, including the MySQL regression, and 3 opt-in Tuya skips. No live OAuth requests or device commands were sent.

Committed locally as `eb528a8`. The working tree is clean, and nothing was pushed.

## Файлове в commit

- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkStore.cs`
- `tests/HomeAutomation.UnitTests/EwelinkMySqlTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
