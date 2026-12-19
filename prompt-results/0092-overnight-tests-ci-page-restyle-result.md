# Резултат 0092: нощна задача — тестове и CI, после останалите страници в новия стил

- **Дата и час:** 2026-12-19, 02:55 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Статус:** завършено (8 от 8 точки)
- **Промпт:** [docs/prompts/0092-overnight-tests-ci-page-restyle.md](../docs/prompts/0092-overnight-tests-ci-page-restyle.md)
- **Подробен прогрес:** [overnight-2026-12-19-progress.md](overnight-2026-12-19-progress.md)

## Commit-и

| Точка | Commit | Какво |
| --- | --- | --- |
| 1 | `27ed440` | Всички backend тестове, включително 70 + 6 opt-in MySQL теста, се пускат; нестабилният тест е оправен; lock-ът за миграции е по схема |
| 2 | `6939760` | `.github/workflows/ci.yml`: backend срещу временен MySQL 8.4 с всички fixtures; frontend: lint, type-check, Vitest, build; `scripts/lint.mjs`; `docs/development/testing-and-ci.md` |
| 3 | `00bc4cc` | Playwright e2e с мокнато API и фиксиран часовник, axe на 12 страници, e2e job в CI; поправени: офлайн Daikin с активни контроли, две сериозни axe нарушения |
| 4 | `4fdb4a4` | Devices: всички филтри в един ред, който се пренася |
| 5 | `7e0305d` | Energy: карти в стила на Live Growatt, легенда с последните стойности, kWh за периода (оценка с покритие), връзка към „Отчет“ |
| 6 | `409f76c` | History: компактен ред със селектори, легенда на покритието, местно време без зона, без хоризонтално превъртане на телефон |
| 7 | `1b42f62` | Alerts: инциденти по дни, иконка за тежестта, статус, местни часове, филтри по дни в зоната на имота, празно състояние |
| 8 | `97a8e5e` | Settings: раздели с иконки и меню; настройките на отчета са тук; броенето на устройства по стаи включва логическите устройства |
| край | този commit | Прогрес, резултат, handoff, граф |

## Какво е направено

- **Тестове и CI.**
  - Backend тестовете с MySQL вече се пускат всички: локално с `tests/mysql-fixtures.sh`, в CI срещу временен `mysql:8.4`.
  - Frontend има lint без нови зависимости и type-check за `src` и `e2e`.
  - E2E с `@playwright/test` и `@axe-core/playwright` (единствените нови dev зависимости). Тестовете работят с мокнато API, Europe/Sofia, bg-BG и фиксиран часовник, без backend и без устройства. Всяка команда е мокната; проверява се само заявката.
- **Страници в новия стил:** Devices, Energy, History, Alerts, Settings. Всяка има свой e2e тест в същия commit. Съществуващите текстове не са превеждани.
- **Решения** (подробно в прогреса):
  - Нови текстове на езика на страницата, освен заглавията на разделите в Settings, които са с имената от промпта.
  - kWh в Energy е интеграл на записаната мощност и не се показва под 50% покритие.
  - Статусите в Alerts са с вече ползваните думи Active / Acknowledged / Resolved.
  - Настройките на отчета се четат от днешния отчет: отделен GET няма.
- **Стаи с 0 устройства:** грешка в броенето. Броячът виждаше само физическите устройства, сложени в стая, а не логическите устройства със своя стая. Поправено в `PropertyManagementStore.RoomsAsync`, всяко устройство се брои веднъж. Данни не са пипани.

## Променени файлове (основни)

- `.github/workflows/ci.yml`, `tests/mysql-fixtures.sh`, `docs/development/testing-and-ci.md`, `README.md`
- `src/frontend/home-automation-web/`:
  - `package.json`, `playwright.config.ts`, `scripts/lint.mjs`
  - `e2e/**`
  - `src/features/{Devices,LogicalDevices,Energy,DaikinPanel,ConfigurationSettings,PropertyManagement,DaikinLocalSettings}.tsx`
  - `src/features/{history,alerts,report,automations,dashboard}/…`
  - `src/shared/dates.ts`, `src/styles.css`
- `src/backend/HomeAutomation.Infrastructure/MySql/PropertyManagementStore.cs` и миграционният lock (точка 1)
- `tests/HomeAutomation.UnitTests/…` и `tests/HomeAutomation.IntegrationTests/…` (преносимост, колекции, броене на стаите)
- `docs/architecture/16-property-room-device-management.md`, `docs/AI_HANDOFF.md`

## Проверки (последно пускане)

- lint: чист.
- typecheck: OK.
- Vitest: 310 минали.
- build: минава.
- e2e: 51/51; axe без нарушения от никакво ниво на 12-те страници.
- backend:
  - 365 + 98 минали без MySQL fixtures;
  - 392 + 98 с fixture за логическите устройства (временен MySQL 8.0.46, спрян и изтрит след теста);
  - 435 + 104 с всички fixtures в точка 2 (MySQL 8.4 под Linux и 8.0.46 под Windows).

## Отворено

- CI не е минавал в GitHub: няма push. Репетицията на e2e под Linux не е изпълнена, защото дискът се напълни.
- **Docker Desktop е в read-only (502).** Моите `ha-ci-mysql` и изтеглените образи остават; трябва ръчно почистване. Свободното място на C: е около 320 MB.
- Недовършеното от 2026-12-05 е без промяна (списък в прогреса).
- Не са сканирани с axe: отворени редактори и диалози, Arrange режимът, състоянията при грешка.
- `docs/ideas/growatt-local-access.md` остава некомитнат: няма отговор дали да влезе.

## Команди за ръчно пускане

- **Deploy към NAS-а** (промените стигат до него само така): `deploy/synology/deploy.ps1`, както е описано в `docs/deployment/synology.md`. Миграции няма.
- **Docker, след рестарт на Docker Desktop:**
  - `docker rm -f ha-ci-mysql`
  - `docker rmi mysql:8.4 mcr.microsoft.com/dotnet/sdk:10.0 python:3-alpine`
  - `docker image prune`
- **Локални e2e:** `npm.cmd run e2e` от `src/frontend/home-automation-web` (първия път: `npx playwright install chromium`).
- **Всички MySQL тестове локално:** `FIXTURE_MYSQL_PORT=3307 FIXTURE_MYSQL_ROOT_PASSWORD=… tests/mysql-fixtures.sh > fixture.env`, после `dotnet test` (виж `docs/development/testing-and-ci.md`). Само срещу временен сървър, никога срещу истинската база.

## Допълнение 2026-12-19 (след освобождаване на място)

- **Backend под Linux** (`dotnet/sdk:10.0` с `mysql:8.4.13` и всички fixtures, като в CI): 435 + 104 минали, 0 пропуснати.
- **E2E под Linux:** не може да се провери на тази машина. В Docker VM (ядро WSL 6.18.58) Chromium и Firefox падат при стартиране с SIGSEGV, без значение от настройките. Проверката остава за първото пускане на CI в GitHub.
- Контейнерът `ha-ci-mysql` е изтрит. Изтеглените образи остават; командата за махането им е в прогреса.
