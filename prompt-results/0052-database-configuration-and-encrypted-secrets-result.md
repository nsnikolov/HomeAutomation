# HomeAutomation — Milestone 6: Database Configuration and Encrypted Secrets

- Промпт: [`0052-database-configuration-and-encrypted-secrets.md`](../docs/prompts/0052-database-configuration-and-encrypted-secrets.md)
- Дата и час: 2026-11-25 14:54:58 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `e470cf66adf0` (2026-11-25 14:54:49, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Completed **Milestone 6A** and committed it locally as `e470cf6`. Phase 6B remains pending.

Settings now supports staging global and property-scoped provider credentials and polling intervals. Credentials are write-only in the UI and encrypted with AES-256-GCM using external key files. Migration `014_configuration_vault.sql` adds profile, audit, and nonce tables and requires no new runtime database grants.

To use the vault, apply migration 014 through the existing migration runner on an approved database, then configure an external key directory and active key ID. Back up the database and retain encrypted copies of every key version needed to restore it. The guide covers Windows setup, container mounts, recovery, and rotation. [Configuration vault guide](../docs/architecture/09-configuration-vault.md)

Both builds passed. Backend tests reported **167 passed and 9 unrelated opt-in skips**, including migration and rotation checks on disposable MySQL 8.0.46. All **49 frontend tests** passed. No live database, credentials, or devices were changed.

The four integrations still use their existing configuration. Phase 6B requires an explicit, validated import and provider cutover, with rollback tested against refreshed OAuth grants. The remaining work is recorded in the [handoff](../docs/AI_HANDOFF.md), and the request is archived as [prompt 0052](../docs/prompts/0052-database-configuration-and-encrypted-secrets.md). Nothing was pushed.

## Файлове в commit

- `README.md`
- `database/migrations/014_configuration_vault.sql`
- `docs/AI_HANDOFF.md`
- `docs/architecture/09-configuration-vault.md`
- `src/backend/HomeAutomation.Api/ConfigurationEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Application/ProviderConfiguration.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ConfigurationKeys.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ProviderConfigurationStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/App.tsx`
- `src/frontend/home-automation-web/src/features/ConfigurationSettings.test.tsx`

Пълен списък: `git show --name-only e470cf66adf0`.

Ръчни команди и отворени въпроси: виж финалното резюме.
