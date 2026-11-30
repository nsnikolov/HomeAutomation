# Задача: Таблото е счупено – GET /api/v1/properties/1/dashboard връща 500

Date: 2026-11-30

## Original prompt

Задача: Таблото е счупено – GET /api/v1/properties/1/dashboard връща 500

Симптом: страницата Dashboard показва „The monitoring service is unavailable“. Всички други endpoints (session, properties, growatt, daikin, notifications) връщат 200. Само /api/v1/properties/1/dashboard връща 500 (traceId 00-adc604e0d9e404e6a0003b0942710057-de835b61ef66db7c-00).

1. Намери причината: виж лога на backend-а за този traceId или възпроизведи заявката локално и вземи exception-а със stack trace.
2. Провери първо дали има неприложени миграции спрямо dev базата (последните задачи добавиха полета за потвърждение на релета, икона/вид на устройство, енергия за деня). Ако е това: приложи миграциите на dev базата и провери, че endpoint-ът връща 200.
3. Ако причината е в кода (например нов тип плочка, null стойност, промяна в tooltip/дати, ново поле в DTO): оправи я в кода. Endpoint-ът на таблото НЕ трябва да гърми целия, ако една плочка или устройство има проблемни данни. Грешката се логва, а плочката се показва като „няма данни“.
4. Добави тест, който възпроизвежда грешката (или проблемните данни) и минава след поправката.
5. Пусни lint, type-check, тестовете и build-а.

Ако всичко минава: направи commit веднага, без да питаш, в текущия branch с ясно съобщение (например „Fix dashboard 500: <причина>“). Само свързаните файлове, без push. Ако не можеш да приложиш миграциите сам, напиши точната команда. Накрая: каква беше причината, какво е оправено, променените файлове и hash-а на commit-а.

## Execution summary

Fixed 2026-11-30.

- **Cause (code, not migrations):** the backend log for the dashboard requests shows `InvalidOperationException: A parameterless default constructor or one matching signature (String Id, String ExternalId, Int64 PropertyId, Int64 RoomId, String Snapshot, Boolean RelayWriteEnabled) is required for EwelinkRow materialization` at `DashboardSources.ReadPhysicalAsync`. Prompt 0073 added `DeviceId`, `RequireConfirmation` and `Icon` to the eWeLink store's `EwelinkRow` record; its own query was updated, but the dashboard reused that record with a six-column query, and Dapper needs a constructor that matches the returned columns exactly (optional parameters do not count). Any property with an eWeLink device failed. The opt-in dashboard MySQL tests, which would have caught it, had not been run for 0073. Migration state was irrelevant: 022/023 are applied and 024/025 are optional for readiness and not read by the dashboard.
- **Fix:** [DashboardSources.cs](../../src/backend/HomeAutomation.Infrastructure/MySql/DashboardSources.cs) reads Daikin, eWeLink and Tuya rows into its own `ProviderRow`, so provider store records can change without breaking the dashboard. Each device's snapshot is deserialized and projected inside a guard: a device that cannot be read is logged (warning 7210, provider and internal device id) and skipped, so its tiles show the source as unavailable (“—”) while the rest of the dashboard loads. `MonitoringDashboardStore` passes its logger.
- **Test:** [DashboardSourcesMySqlTests.cs](../../tests/HomeAutomation.UnitTests/DashboardSourcesMySqlTests.cs) (opt-in, empty disposable schema) stores one valid eWeLink device, which made the old code throw, and one with an unreadable snapshot; it asserts the valid device's sources load, the bad one is skipped with one warning, and the store catalog still returns them.
- **Verification:** the new test and the existing dashboard MySQL test passed on disposable MySQL 8.0.46 schemas; a temporary read-only probe (deleted) ran the fixed `MonitoringDashboardStore.ReadAsync` against the dev database for property 1: 16 sources with readings, including the eWeLink ones, and no exception. Backend Release build 0 warnings, 300 + 73 passed; Vitest 225 passed; production build passed. The running backend still serves the old build until it is restarted.
