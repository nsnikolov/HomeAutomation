# Резултат: Таблото е счупено – GET /api/v1/properties/1/dashboard връща 500

- **Промпт:** [docs/prompts/0076-fix-dashboard-500.md](../docs/prompts/0076-fix-dashboard-500.md)
- **Дата и час:** 2026-11-30 11:36 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `d0ecf9d` (2026-11-30 11:36) Fix dashboard 500: stop materializing the eWeLink store row in dashboard sources
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Таблото е оправено в commit `d0ecf9d`, без push. Причината беше в кода, не в миграциите. Ще заработи на живо след рестарт на backend-а.

**Причина:** в 0073 добавих три полета (`DeviceId`, `RequireConfirmation`, `Icon`) към записа за eWeLink устройства в `EwelinkRow`. Заявката на eWeLink страницата я обнових, но таблото четеше същия запис със своя стара заявка с 6 колони. Dapper иска конструктор, който съвпада точно с върнатите колони, затова таблото гърмеше за всеки имот с eWeLink устройство. В лога на backend-а грешката е:

`InvalidOperationException … EwelinkRow materialization` в `DashboardSources.ReadPhysicalAsync`.

Конкретния traceId го нямаше в лога, но всички грешки за таблото там са тази. Пропуснах го, защото не пуснах тестовете на таблото срещу MySQL, които не вървят по подразбиране.

**Миграциите не са причината.** 022/023 са приложени. 024/025 таблото не ги чете и не са задължителни, за да тръгне backend-ът.

**Какво оправих:**
- Таблото чете Daikin, eWeLink и Tuya устройствата със собствен тип ред (`ProviderRow`). Промяна в записите на някой доставчик вече не може да го счупи.
- Всяко устройство се обработва поотделно. Ако снимката му не може да се прочете, грешката се логва (warning 7210), устройството се пропуска и плочките му показват „—“. Останалото табло се зарежда нормално.

**Проверка:**
- **Нов тест:** `DashboardSourcesMySqlTests` използва едно нормално eWeLink устройство, с което старият код гърмеше, и едно с нечетима снимка. Минава заедно със съществуващия тест на таблото върху временни бази.
- **Реалните данни:** с временна проверка само за четене (вече изтрита) пуснах поправения код срещу dev базата за имот 1. 16 източника, включително eWeLink, се зареждат с данни, без грешка.
- **Backend:** build-ът е без предупреждения; 300 unit и 73 integration теста минават.
- **Frontend:** 225 теста и build-ът минават. Lint скрипт в проекта няма.

**За да заработи на живо**, рестартирай backend-а от корена на репото:
```powershell
.\restart-backend.ps1
```

**Променени файлове:**
- `src/backend/HomeAutomation.Infrastructure/MySql/DashboardSources.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MonitoringDashboardStore.cs` (подава логера)
- `tests/HomeAutomation.UnitTests/DashboardSourcesMySqlTests.cs` (нов)
- `docs/prompts/0076-fix-dashboard-500.md`, индексът на промптовете и `docs/AI_HANDOFF.md`
