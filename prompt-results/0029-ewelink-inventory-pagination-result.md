# Fix eWeLink inventory pagination for the missing seventh device

- Промпт: [`0029-ewelink-inventory-pagination.md`](../docs/prompts/0029-ewelink-inventory-pagination.md)
- Дата и час: 2026-11-23 13:47:54 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `b681a6672959` (2026-11-23 13:47:43, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Fixed eWeLink discovery so a short page with six of seven reported things triggers a follow-up request when the cursor advances. Discovery still stops on an empty or repeated page or when the request budget is reached. Sanitized diagnostics record the stop reason. [CoolKit pagination documentation](https://github.[REDACTED].0.md#get-thing-list)

Mocked tests confirmed that discovery imports a seventh device when CoolKit returns it and keeps the inventory partial when it doesn’t. **Thermostat Bidon remains unverified** until a normal poll returns it. No live provider requests or device commands were sent.

Both builds passed. Backend tests recorded **125 passed and 5 opt-in MySQL skips**. All **27 frontend tests** passed. Committed locally as `b681a66`. Nothing was pushed.

## Файлове в commit

- `docs/integrations/ewelink-cloud.md`
- `src/backend/HomeAutomation.Infrastructure/Ewelink/EwelinkClient.cs`
- `tests/HomeAutomation.UnitTests/EwelinkTests.cs`

Ръчни команди и отворени въпроси: виж финалното резюме.
