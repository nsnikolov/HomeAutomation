# Нощна задача 2026-12-19 — прогрес

Промпт: [docs/prompts/0092-overnight-tests-ci-page-restyle.md](../docs/prompts/0092-overnight-tests-ci-page-restyle.md) (commit `bc2146d`). Инструмент: Claude Code.

| Точка | Статус | Commit | Бележка |
| --- | --- | --- | --- |
| 1 Здраво начало на тестовете | готово | `27ed440` | 70+6 opt-in MySQL теста вече се пускат; 1 нестабилен тест оправен; lock-ът за миграции е по схема |
| 2 CI с GitHub Actions | готово | този commit („Overnight 19.12 2“) | `ci.yml`: backend с всички MySQL тестове срещу временен mysql:8.4; frontend: lint, type-check, тестове, build |
| 3 E2E с Playwright | | | |
| 4 Devices | | | |
| 5 Energy | | | |
| 6 History | | | |
| 7 Alerts | | | |
| 8 Settings | | | |

## Недовършено от нощта на 2026-12-05 (само изброено, извън тази задача)

От [overnight-2026-12-05-progress.md](overnight-2026-12-05-progress.md):

- Валидационните грешки на редактора на автоматизациите при запис са още на английски (оставени за отделна задача).
- Съхранените данни за 34,7 kWh на Growatt slave не са проверени (нямаше достъп до базата); Отчетът само ги маркира като „съмнителни“.
- Риск в историята: след временен спад на дневен брояч посред деня отскокът може да се брои втори път (съзнателно, тествано поведение; не е сменяно без данни).
- Твои решения: `hundredDaysKwh` за измерена дневна енергия на eWeLink (заявка до устройството); дали slave броячът да се изключва от сумите при „съмнителен“.
- По желание: фоновото събиране на мощност на eWeLink (`Ewelink:ContinuousElectricalCollection=true`) по 24-часовата проверка.

## Точка 1: здраво начало на тестовете

**Преди** (2026-12-19 00:40, HEAD `bc2146d`):

| Набор | Резултат | Време |
| --- | --- | --- |
| Backend по подразбиране (`dotnet test`, без MySQL) | 463 минали, 76 пропуснати (opt-in MySQL), 0 паднали | 32 s (+ build 38 s) |
| Backend с MySQL fixtures (първо пускане) | 527 минали, 12 паднали | ~90 s |
| Frontend (Vitest) | 303 минали | 52–57 s |

**След:**

| Набор | Резултат | Време |
| --- | --- | --- |
| Backend по подразбиране | 463 минали, 76 пропуснати, 0 паднали | 31 s |
| Backend с MySQL fixtures (свежи, два пъти подред) | **539 минали**, 0 пропуснати, 0 паднали | ~70 s |
| Frontend | 303 минали (два пъти) | 47–52 s |

**Какво беше и какво е оправено:**

- **76-те пропуснати теста** изискват отделни MySQL схеми (`HOMEAUTOMATION_*_TEST_MYSQL`). Нямаше скрипт, който да ги подготвя. Новият `tests/mysql-fixtures.sh` прави това на временен сървър: създава схемите, мигрира предварително тези, които го изискват (със собствения `--migrate` на API-то), създава runtime акаунти само с DML права плюс production правата DELETE на `dashboard_groups`/`rooms` за `logical_runtime` и пише променливите. Отказва порт 3306 и не се ползва срещу истинска база. Локално го пуснах срещу временна инстанция на MySQL 8.0.46 (порт 3399, само 127.0.0.1, данни в scratchpad). Не е пипана нито локалната dev база, нито NAS-ът.
- **„Could not acquire the schema migration lock“ (3 теста):** `GET_LOCK` имената са общи за целия сървър, а при паралелни тестове 15 схеми се мигрират едновременно и чакането надхвърля 30 s. Lock-ът вече е ограничен до схемата (`CONCAT(name, ':', SHA2(DATABASE()))`), както `TelemetryRollups` вече правеше. В production има една схема на сървър, така че поведението е същото: една схема се мигрира от един runner наведнъж.
- **DELETE denied / „no such grant“ (8 теста):** настройката на fixture-а беше непълна (моят първи вариант), не беше грешка в тестовете. Оправено в скрипта.
- **Нестабилен тест `EwelinkCollectionTests.LostAcknowledgementsBackOffPerMeterThenReconnectTheSocket`** (вече отбелязан в handoff-а като интермитентен под натоварване). Тестовият часовник се движи от всички таймери, включително периодичните. Под натоварване виртуалното време изпреварва и 1-минутният back-off на **първия** метър изтича преди проверката. Тестът вече проверява **последния** непотвърден метър, чийто back-off току-що е започнал. Намерението е същото. Под паралелно натоварване: 20/20 минали.
- Тестовете, които искат „fresh“ схема, падат при повторно пускане върху вече ползвани схеми. Това е по дизайн: скриптът пресъздава схемите при всяко пускане.
- **Lint:** във frontend-а няма lint скрипт, а нови зависимости (ESLint) са забранени. Решение в точка 2.

## Точка 2: CI с GitHub Actions

**Направено:**

- `.github/workflows/ci.yml` (името е сменено от „Foundation checks“ на „CI“) се пуска при push и pull request към всеки branch. `permissions: contents: read`, без секрети, без deploy, нищо към NAS-а. При нов push по същия branch предишното пускане се спира.
  - **backend:** restore, build Release, временен `mysql:8.4` контейнер в runner-а, `tests/mysql-fixtures.sh` (пише в `$GITHUB_ENV`), `dotnet test` с всички 539 теста. При неуспех `.trx` файловете се качват като artifact `backend-test-results` (14 дни). Кеш на `~/.nuget/packages`.
  - **frontend:** `npm ci`, `npm run lint`, `npm run typecheck`, `npm test`, `npm run build`. npm кешът е от `setup-node`.
- `npm run lint` е нов скрипт без зависимости (`scripts/lint.mjs`). Хваща `.only(`, `debugger`, `console.log(`, `@ts-ignore`/`@ts-nocheck` и маркери от merge конфликт в `src/` и `e2e/`. Проверено е, че хваща нарочно вкарани проблеми. `npm run typecheck` е `tsc --noEmit`.
- Документация: [docs/development/testing-and-ci.md](../docs/development/testing-and-ci.md) (къде се виждат резултатите в GitHub и как се пуска същото локално). README → „Verify changes“ сочи към нея.
- Преносимост на MySQL тестовете към Linux (CI):
  - **Акаунтите:** под Linux MySQL съпоставя TCP клиент от 127.0.0.1 с `'user'@'127.0.0.1'`, а не с `'localhost'`. Runtime акаунтите във fixture скрипта вече са на `127.0.0.1`.
  - **Правата:** двата теста, които сами дават или отнемат права (`ApiTests` за dashboard save, `PropertyManagementMySqlTests` за rooms), ги дават на акаунта, с който реално са свързани (`SELECT CURRENT_USER()`), вместо на твърдо зададено `@'localhost'`.
  - **Обща схема:** `EwelinkCollectionMySqlTests` и `TelemetryHistoryMySqlTests` ползват една и съща схема (`homeautomation_history_test`) и паралелно се блокираха (timeout 30 s). Сега са в обща xUnit колекция `history-mysql`.

**Проверки:**

- Release build: 0 предупреждения.
- Backend с fixtures на Windows (MySQL 8.0.46): 435 + 104 минали.
- **Репетиция на CI под Linux:** `mcr.microsoft.com/dotnet/sdk:10.0` в мрежата на контейнер `mysql:8.4.13` на порт 3307, със същата стъпка за fixtures (обвивка около `docker exec … mysql`, както в `ci.yml`). Минаха 435 + 104, 0 паднали, 0 предупреждения.
- Frontend: lint чист, typecheck OK, Vitest 303 минали, build минава. YAML-ът е проверен с PyYAML (временен контейнер).
- `tests/startup-diagnostics.tests.ps1` минава.

**Решения:**

- **MySQL в CI:** `docker run --network host`, а не `services:`. При service контейнер с публикуван порт клиентът идва от адреса на bridge-а и не съвпада с акаунтите на `127.0.0.1`. Портът е 3307, защото fixture-ите на configuration и provider отказват 3306. Паролата `fixture-root` е изхвърлена стойност за временния сървър, не секрет.
- **Backend lint (`dotnet format`) не е добавен.** Build-ът вече е с 0 предупреждения и анализаторите на SDK-то. `dotnet format --verify-no-changes` върху цялото решение би изисквал масово преформатиране, което е извън тази точка.
- **`tests/synology-deploy.tests.ps1` и `startup-diagnostics.tests.ps1` не са в CI.** Изискват Windows PowerShell 5.1 (`powershell.exe`). Пускат се локално (описано е в документацията).
- **Версии на actions:** `actions/cache@v4` и `actions/upload-artifact@v4` (стабилни). checkout, setup-dotnet и setup-node са на версиите, които файлът вече ползваше.

**Остава:** реално пускане в GitHub (няма push по правилата). Първият push ще покаже дали runner-ът се държи като репетицията.
