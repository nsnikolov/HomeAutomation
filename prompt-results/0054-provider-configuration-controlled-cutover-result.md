# HomeAutomation — Milestone 6B: Provider Configuration Migration and Controlled Cutover

- Промпт: [`0054-provider-configuration-controlled-cutover.md`](../docs/prompts/0054-provider-configuration-controlled-cutover.md)
- Дата и час: 2026-11-25 16:21:29 (Europe/Sofia)
- Инструмент: Codex
- Статус: завършено
- Свързани commit-и: `c044da806e0d` (2026-11-25 16:21:22, Europe/Sofia)

Възстановено от историята на сесиите на Codex на 2026-11-30

## Финално резюме

Implemented Milestone 6B for Growatt, Daikin ONECTA, eWeLink, and Tuya. Committed locally as `c044da8`. Nothing was pushed.

Each provider defaults to Legacy and can be switched individually to a complete vault profile on restart. The import command supports a read-only dry run, reports field names without values, and requires an explicit matching revision to replace conflicting settings. An invalid selected vault profile stops startup with a diagnostic. Both sources use the same encrypted OAuth grant stores, so rollback preserves refreshed grants.

**Deployment:** Apply migration 016 through the existing runner, then dry-run and import one provider before selecting `Vault` and restarting. Growatt supports a property profile whose SiteKey matches that property. Daikin, eWeLink, and Tuya use global profiles. The live cutover remains an administrator action. [Import, activation, and rollback guide](../docs/architecture/09-configuration-vault.md#phase-6b-provider-cutover)

Both builds passed. Backend tests reported **174 passed and 9 unrelated opt-in skips**, and all **51 frontend tests** passed. Disposable MySQL 8.0.46 verified import, startup, fail-closed behavior, and OAuth rollback with synthetic grants. No live database or provider was contacted.

Updated the [handoff](../docs/AI_HANDOFF.md) and archived [prompt 0054](../docs/prompts/0054-provider-configuration-controlled-cutover.md).

## Файлове в commit

- `README.md`
- `database/migrations/016_provider_runtime_configuration.sql`
- `docs/AI_HANDOFF.md`
- `docs/architecture/09-configuration-vault.md`
- `src/backend/HomeAutomation.Api/Program.cs`
- `src/backend/HomeAutomation.Api/ProviderConfigurationStartup.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ProviderConfigurationStore.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ProviderOptionMapping.cs`
- `src/backend/HomeAutomation.Infrastructure/Configuration/ProviderRuntimeStore.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/Migrations.cs`
- `src/frontend/home-automation-web/src/features/ConfigurationSettings.tsx`
- `tests/HomeAutomation.IntegrationTests/ProviderCutoverTests.cs`

Пълен списък: `git show --name-only c044da806e0d`.

Ръчни команди и отворени въпроси: виж финалното резюме.
