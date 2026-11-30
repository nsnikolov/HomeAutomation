# HomeAutomation — Milestone 6A.1: Separate Secret and Non-Secret Configuration

- Промпт: [`0053-separate-secret-provider-configuration.md`](../docs/prompts/0053-separate-secret-provider-configuration.md)
- Дата и час: 2026-11-25 15:34:26 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `abdccd690517` (2026-11-25 15:34:19, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Completed Milestone 6A.1 in local commit `abdccd6`. Nothing was pushed.

Settings now displays and edits Daikin Client ID, eWeLink App ID, Tuya Access ID and Linked User ID as ordinary values within the authorized scope. Polling intervals remain ordinary values. API tokens and provider secrets stay encrypted with AES-256-GCM. Settings shows only whether a secret is configured, and a blank secret input preserves the saved value. Existing provider integrations and OAuth storage were unchanged.

**Deployment:** Apply [migration 015](../database/migrations/015_configuration_identifiers.sql) through the existing migration runner. Migration 014 and its checksum are unchanged. If Settings flags previously encrypted identifiers, run `--convert-configuration-identifiers` with the original key files. Conversion is transactional and safe to rerun. [Deployment and conversion guide](../docs/architecture/09-configuration-vault.md#convert-identifiers-staged-under-migration-014)

Both builds passed. Backend tests reported **167 passed and 9 unrelated opt-in skips**. All **51 frontend tests** passed. Disposable MySQL 8.0.46 verified the upgrade, conversion rollback when a key was missing, and secret rotation. No live database or provider was contacted.

Updated the [handoff](../docs/AI_HANDOFF.md) and archived [prompt 0053](../docs/prompts/0053-separate-secret-provider-configuration.md).

## Файлове в commit

- `database/migrations/015_configuration_identifiers.sql`
- `docs/AI_HANDOFF.md`
- `docs/architecture/09-configuration-vault.md`
- `src/backend/HomeAutomation.Api/ConfigurationEndpoints.cs`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Application/ProviderConfiguration.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ProviderConfigurationStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/ConfigurationSettings.test.tsx`
- `src/frontend/home-automation-web/src/features/ConfigurationSettings.tsx`
- `src/frontend/home-automation-web/src/shared/types.ts`
- `tests/HomeAutomation.IntegrationTests/ConfigurationApiTests.cs`
