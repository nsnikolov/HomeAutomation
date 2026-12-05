# Локално четене на климатиците Daikin по LAN с резервен облак (ONECTA) — резултат

- **Дата и час:** 2026-12-05 18:59 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit (`Daikin local LAN source (read-only) with ONECTA fallback`)
- **Статус:** завършено

## Какво е направено

**Адаптер `daikin-local`**

- Само за четене, изключен по подразбиране.
- **Клиентът** прави само GET към `/common/basic_info`, `/aircon/get_control_info` и `/aircon/get_sensor_info`. `/aircon/get_week_power` е разрешен, но не се чете.
- **Адреси:** само изрично зададени IPv4 адреси от 10/8, 172.16/12 и 192.168/16.
- **Ограничения на заявката:** без redirect-и, timeout 3 s, отговор до 8 KB.
- **Парсер:** `key=value`; отговорът трябва да е `ret=OK`; невалидните двойки се изпускат.
- Няма път или метод за `set_*`. Тест проверява, че публичният интерфейс е само `GetAsync(host, path, ct)`.

**Съпоставяне на полетата**

| Поле | Става | Бележка |
| --- | --- | --- |
| `pow` | `SwitchOn` | |
| `mode` | `OperatingMode` | 0/1/7 auto, 2 dry, 3 cooling, 4 heating, 6 fanOnly — същите стойности като ONECTA |
| `stemp` | `TargetTemperature` | |
| `htemp` | `Temperature` | |
| `otemp` | `OutdoorTemperature` | |
| `hhum` | `Humidity` | само ако е число |
| `f_rate` | `FanSpeed` | A → auto, B → quiet, 3–7 → фиксирана скорост 1–5 (скалата на ONECTA) |
| `err` | грешка на картата | „LAN-код“, не се пише в telemetry |

- `-`, `--`, `M` и `999` остават липсващи, никога 0.

**Запис в базата**

- Към същото вътрешно устройство и `climate` endpoint като ONECTA, със source `daikin-local` и `timestamp_source = serverReceived`.
- Не пише `device_state`, connectivity, грешки или инвентар.
- Няма миграция.

**Защита при сменен адрес**

- Името от `basic_info` се сравнява с ONECTA името или с потребителското име на устройството.
- При разлика: warning веднъж и нищо не се записва, докато не съвпадне.

**Worker (`DaikinLocalWorker`)**

- Чете устройствата едно след друго, без паралелни заявки.
- Backoff на устройство: 2×, 4×… до 5 мин; другите устройства не спират.
- Едно Information съобщение при смяна достъпно ↔ недостъпно.
- Недостъпната локална връзка не прави устройството offline.
- ONECTA (честота, квота, команди, потвърждение) е непроменен.

**Кой източник се показва**

- Едно правило (`SourceSelection.Pick`): най-прясното показание в рамките на свежестта на своя източник; при равенство — локалното; ако няма свежо — най-новото.
- Ползват го: `/state` и наличността, таблото (ключовете `daikin:` на плочките не се сменят), алармите (каталог и оценка), тригерите на автоматизациите и Daikin страницата.
- Свежест на `daikin-local`: `2 × PollSeconds + 30 s` (150 s), същото и като hold в историята.
- На картата: „Локално · преди 20 s“ или „Облак · преди 6 мин“, с tooltip защо (например „Локалната връзка не е достъпна.“). Източникът е и в „Детайли“.
- Контролите, допустимостта на командите и потвърждението остават от ONECTA.

**История**

- ONECTA остава предпочитаният поток.
- На страницата History се появява избор **Поток** („Локално (LAN)“ → `source=daikin-local`), когато устройството има и двата потока.
- Как по-късно локалният да стане предпочитан: описано в `docs/integrations/daikin-local.md`.

**Скриптовете за пробата**

- Вече са в `tools/lan-probe/`; дублираните копия в корена са махнати.
- Резултатите (`*.txt`) са в `.gitignore`.

## Променени файлове

- **Нови, backend:**
  - `src/backend/HomeAutomation.Domain/SourceSelection.cs`
  - `src/backend/HomeAutomation.Infrastructure/DaikinLocal/DaikinLocalOptions.cs`
  - `src/backend/HomeAutomation.Infrastructure/DaikinLocal/DaikinLocalClient.cs`
  - `src/backend/HomeAutomation.Infrastructure/DaikinLocal/DaikinLocalPoller.cs`
  - `src/backend/HomeAutomation.Infrastructure/DaikinLocal/DaikinLocalStore.cs`
  - `src/backend/HomeAutomation.Infrastructure/DaikinLocal/DaikinLocalRegistration.cs`
  - `src/backend/HomeAutomation.Infrastructure/Daikin/DaikinLocalView.cs`
  - `src/backend/HomeAutomation.Api/DaikinLocalWorker.cs`
- **Нови, тестове:** `tests/HomeAutomation.UnitTests/DaikinLocalTests.cs`, `DaikinLocalMySqlTests.cs`
- **Нови, документация и скриптове:**
  - `docs/integrations/daikin-local.md`
  - `tools/lan-probe/*.ps1`
  - `docs/prompts/0086-…`
  - този файл
- **Променени, backend:**
  - Domain: `Telemetry.cs` (флаг `serverReceived` и за boolean/status показания)
  - Application: `LogicalDevices.cs`
  - Infrastructure: `DaikinService.cs`, `MonitoringReader.cs`, `AlertSignalReader.cs`, `DashboardSources.cs`, `MonitoringDashboardStore.cs`, `TelemetryRollups.cs` (hold), `TelemetryHistoryReader.cs`, `LogicalDeviceStore.cs`
  - Api: `LogicalDeviceEndpoints.cs`, `Program.cs`, `appsettings.json` (`DaikinLocal:Enabled = false`)
- **Променени, frontend:** `shared/types.ts`, `shared/api.ts`, `shared/dates.ts` (`formatAge`), `features/DaikinPanel.tsx`, `features/history/HistoryPage.tsx`, `styles.css`; тестове `DaikinPanel.test.tsx`, `HistoryPage.test.tsx`
- **Променени, други:**
  - `tests/HomeAutomation.IntegrationTests/LogicalDeviceApiTests.cs`
  - `.gitignore`
  - документация: `docs/AI_HANDOFF.md`, `docs/architecture/05-integrations.md`, `docs/architecture/adr/0004-cloud-first-integrations.md`, `docs/prompts/README.md`

## Проверки

**Backend**

- Release build: 0 предупреждения.
- `dotnet test` без MySQL: 361 unit (24 нови) + 78 integration минават.

**Временни MySQL 8.0.46 схеми**

- `DaikinLocalMySqlTests` минава.
- Наборите за табло, аларми, автоматизации, история, енергия и термопомпа: 79 минават.
- `PropertyManagementMySqlTests.RoomsAreOptional…` пада, защото на тестовия сървър няма акаунта `logical_runtime`. Тестът и кодът му не са пипани; не създадох акаунт.

**Frontend:** Vitest 279 (3 нови); type-check и build минават. Няма lint script.

**Не е проверено:** нито една заявка не е пратена към реално устройство (само мокове); работа на живо в Стъргел.

## Как се включва (User Secrets)

`<kitchenId>` и `<room1Id>` са вътрешните номера на устройствата. Вижда се в адреса: Devices → отвори устройството → `/properties/1/devices/<id>`.

```powershell
$api = 'src/backend/HomeAutomation.Api'
dotnet user-secrets set --project $api 'DaikinLocal:Enabled' 'true'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:0:Host' '192.168.0.110'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:0:DeviceId' '<kitchenId>'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:1:Host' '192.168.0.121'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:1:DeviceId' '<room1Id>'
```

След това рестартирай API-то. По желание: `DaikinLocal:PollSeconds` (15–900, по подразбиране 60).

## Отворено

- Първото пускане в Стъргел.
- DHCP резервация на .110 и .121 в рутера.
- Командите (`set_control_info`) са съзнателно извън обхвата.
- Проверките в автоматизациите за „вече е в това състояние“ и „ръчна команда“ четат ONECTA snapshot-а, както преди.
- `graphify update .` е пуснат след промените (графът не влиза в commit-а).

## Миграции

Няма.
