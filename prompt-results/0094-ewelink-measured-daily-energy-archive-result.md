# eWeLink: автоматичен архив на измерените дневни kWh (hundredDaysKwh)

- **Дата и час:** 2026-12-31, 18:20–18:55 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit
- **Статус:** завършено (кодът, тестовете и документацията). Миграцията, включването и импортът на NAS-а са за потребителя, при deploy.

## Какво е направено

1. **Поправено разкодиране** (`EwelinkEnergyHistory.Decode`): групата е `b0 b1 b2`, kWh = `b0 + b1/10 + b2/100`, а `b1` и `b2` трябва да са цифри 0–9. Иначе резултатът е `invalidData` с причина `invalidDigits`. Суровият низ от теста на живо дава точно 10.63 / 14.66 / 17.26 / 35.04 / 0.05 и 1079.74 kWh за индекси 1–99. Бележките за SonoffLAN и за „предположение“ са махнати от кода, страницата и документацията. Индекс 0 е днешният незатворен ден по часовата зона на имота, индекс i е днес − i.
2. **Миграция 032** `device_energy_measured_days`:
   - колони: device_id, property_id, local_date (PK device_id + local_date), kwh DECIMAL(8,2), source `device`/`export`, fetched_at_utc, imported_at_utc, updated_at_utc, device_time_zone;
   - CHECK за source и kwh ≥ 0;
   - незадължителна за readiness: `Migrations.VerifyMeasuredEnergyAsync` иска 025 и 032.
3. **Дневен архив** (`EwelinkEnergyArchiveWorker` + `EwelinkEnergyArchiveSchedule`, `EwelinkEnergyArchive`):
   - ключ `EwelinkEnergyHistory:Enabled`, по подразбиране false; нужен е и `Ewelink:EnableWebSocket`;
   - проход около минута след старт, после на всеки час и веднага след 00:30 местно време; нищо между 23:50 и 00:30;
   - реле е „дължимо“, ако няма успешно прибиране за текущия местен ден. Изборът е по правилата на пробата: собствено, UIID 5/32, онлайн, назначено, неизвадено от употреба;
   - offline релета се пропускат с един Information ред на ден;
   - по едно реле, 30 s между заявките, таксуване в бюджета като пробата (същият `RequestEnergyHistoryAsync`);
   - при 504/timeout/noData/invalidData нов опит след 1 час, най-много 3 на реле на местен ден. Отказ преди изпращане (няма сокет, бюджет, 10-минутният лимит) не се брои за опит; при липса на сокет проходът спира;
   - ако ръчната проба вече е върнала данни днес за релето, архивът ги записва без нова заявка (`EwelinkSocketLink.ProbeSucceeded`/`LastProbe`). Когато архивът е включен, пробата също записва затворените дни. Иначе само показва (в отговора има `closedKwh` и `archived`).
4. **Запис** (`SaveDeviceDaysAsync`, в транзакция със `SELECT … FOR UPDATE`):
   - нов ден се вмъква;
   - `export` ред се заменя от стойност на релето;
   - разлика над 0,005 kWh спрямо записана стойност на релето → update и Warning с двете стойности;
   - иначе се отбелязва само `fetched_at_utc`;
   - на всяко прибиране има един лог ред с бройките нови / обновени / заменен експорт / непроменени и с най-стария и най-новия ден.
5. **Импорт на експортите:** `--import-ewelink-export=<xlsx> --device=<id> --exported-on=yyyy-MM-dd [--dry-run]`.
   - Четецът е `EwelinkExportReader`: zip + XmlReader, без нова зависимост. Приема inline, shared и числови клетки и отказва повторена дата.
   - Взима само дните от exported-on − 99 до exported-on − 1 и вмъква само липсващите, със source `export`. Стойност на релето никога не се заменя.
   - Dry run показва броя и сумата, без да пише.
   - Командите за четирите файла и SELECT-ът за device id са в `data/ewelink-exports/README.md`. Файловете влизат в commit-а като тестови данни.
6. **Дневна енергия:**
   - `DeviceEnergyDays.Summarize`/`ComputeAsync` взимат измерената стойност за затворен ден: source `measured`, coverage 1;
   - денят днес и дните без измерване остават оценка;
   - `RefreshPropertyAsync` гледа последните 7 дни: изчислява вчера и без ред, запълва дупки след първия записан ден на устройството, преизчислява ден, за който е дошло или се е променило измерване;
   - отчетът (`EnergyReports`) подава измерените стойности за ден. Сумите на отчета, които смесват измерено и оценено, вече се показват като „оценка“ (`EnergyReportMath.Sum`). На ред на устройство пише „измерено“ или оценка с покритие;
   - картата „Днес“ е винаги днешният ден, т.е. оценка. History показва само телеметрия (оценка от мощността) и не смесва.
7. **Deploy файлове:** `compose.synology.yaml` получи `EwelinkEnergyHistory__Enabled: ${HA_EWELINK_ENERGY_HISTORY:-false}`, а `.env.synology.example` – коментиран ред. Vault и OAuth не са пипани.
8. **Документация:** `docs/integrations/ewelink-cloud.md` (формат, архив, ключ, импорт), `docs/AI_HANDOFF.md`, индекс на промптите, резюме под промпта.

## Променени файлове

- Backend:
  - нови: `Ewelink/EwelinkEnergyArchive.cs`, `Ewelink/EwelinkExportReader.cs`, `Api/EwelinkExportImportCommand.cs`, `database/migrations/032_device_energy_measured_days.sql`;
  - променени: `Ewelink/EwelinkEnergyHistory.cs`, `EwelinkService.cs` (конструктор и DI), `EwelinkSocketWorker.cs` (`EwelinkSocketLink`), `MySql/DeviceEnergyDays.cs`, `MySql/EnergyReports.cs`, `MySql/Migrations.cs`, `Api/Program.cs`, `Api/ProviderConfigurationStartup.cs` (`--dry-run` с новата команда).
- Frontend: `features/ewelink/EnergyHistoryProbe.tsx`, `shared/types.ts`, `features/EwelinkPanel.test.tsx`.
- Тестове:
  - нови: `EwelinkEnergyArchiveTests.cs`, `EwelinkExportImportCommandTests.cs`;
  - променени: `EwelinkEnergyHistoryTests.cs`, `DeviceEnergyTests.cs`, `EwelinkCollectionMySqlTests.cs`, `ApiTests.cs`.
- Deploy и данни: `deploy/synology/compose.synology.yaml`, `deploy/synology/.env.synology.example`, `data/ewelink-exports/*` (4 xlsx файла + README).

## Проверки

- **Release build:** 0 предупреждения.
- **Windows без fixtures:** 420 + 107 минали (MySQL тестовете се пропускат без fixtures).
- **Linux** (`dotnet/sdk:10.0` с временен `mysql:8.4` на порт 3307 и всички fixtures, като в CI): 493 + 113 минали, нито един пропуснат. При първото пускане паднаха два нови MySQL теста, и двата заради грешка в самия тест: в fixture-а липсваха редовете в `devices`, които в production създава първият запис на телеметрия, а ден без показания е `none`, не `estimated`. След поправката минават.
- **Нови тестове:**
  - разкодиране на живия низ и invalidDigits;
  - индекс → дата около полунощ, лятно/зимно време;
  - живият низ = експортът на Inverter In, ден по ден (99 дни, 1079.74); другите три експорта; shared/inline/числови клетки, дубликати;
  - графикът с фалшив часовник: веднъж на ден, 30 s между заявките, наваксване, offline веднъж в лога, 3 опита след по 1 час, 23:50–00:30, отказ преди изпращане не е опит, изключен worker;
  - измереното печели само за затворен ден;
  - аргументи на CLI командата.
- **MySQL тестове:**
  - пробата с включен архив записва 99 дни без днешния, сума 1079.74, `device_time_zone`;
  - архивът използва днешната проба без нова заявка, без дублиране;
  - импорт: dry run не пише, прозорец 99 дни, само липсващи дни, експорт не заменя релето;
  - стойност на релето заменя експорт; разлика ≤ 0,005 е непроменена, > 0,005 обновява и се докладва; `LastFetchedAsync`;
  - `DeviceEnergyDays`: вчера без ред, запълнена дупка след пропуснати полунощи, измереното заменя оценката с покритие 1, коригирана стойност се взима веднъж, днес остава оценка.
- **Frontend:** lint чист, type-check (`src` и `e2e`), Vitest 313, build, Playwright 51/51.
- Няма заявка към реле или към реалния eWeLink акаунт, няма deploy, миграцията не е пускана на NAS-а, няма push. Временният MySQL контейнер е изтрит.

## Как се включва на NAS-а

1. Deploy на новия образ (миграция 032 се прилага от `migrate` при deploy, след твоето одобрение):
   ```powershell
   .\deploy\synology\deploy.ps1 -NasHost synology-lidice.tail371188.ts.net -SshUser hadeploy -DryRun
   .\deploy\synology\deploy.ps1 -NasHost synology-lidice.tail371188.ts.net -SshUser hadeploy
   ```
2. `deploy.ps1` не копира `compose.yaml`. Копирай новия веднъж:
   ```powershell
   scp -O deploy/synology/compose.synology.yaml "hadeploy@synology-lidice.tail371188.ts.net:/volume1/docker/homeautomation/compose.yaml"
   ```
3. В `/volume1/docker/homeautomation/.env` добави реда:
   ```
   HA_EWELINK_ENERGY_HISTORY=true
   ```
4. Рестартирай `app`, за да вземе новия ключ: `sudo docker compose up -d app` от папката на проекта, или пусни deploy още веднъж.

Архивът иска и включен WebSocket (`Ewelink:EnableWebSocket` в eWeLink профила). Пробата от 0093 вече работи, така че той е включен.

## Импорт на експортите

След deploy с миграция 032 изпълни командите от `data/ewelink-exports/README.md`. Те са за четирите файла (Inverter In, Inverter out, Boiler, Cooker), първо с `--dry-run`, после без него, в еднократен контейнер `sudo docker compose run --rm --no-deps -v "$PWD/imports:/imports:ro" app …`. Device id се взима от SELECT-а в README-то.

Ако архивът вече е прибрал данните от релетата, импортът не променя нищо: всички дни ще са „already stored“. Тогава е полезен само за дни, които релето вече е изтървало.

## Какво да се провери след първото прибиране

- В `sudo docker compose logs app` има ред „eWeLink energy history archive enabled …“. До около 2 минути след старта има по един ред „eWeLink energy history archived from the device for device N (…): 99 new, 0 updated, 0 replaced export, 0 unchanged days, oldest …, newest …“ за всяко онлайн реле, на 30 s едно от друго. Heatpump дава един ред „skips device … offline“.
- В базата:
  ```sql
  SELECT device_id, COUNT(*), MIN(local_date), MAX(local_date), SUM(kwh), MIN(source), MAX(source)
  FROM device_energy_measured_days GROUP BY device_id;
  ```
  За всяко реле: 99 дни, последният е вчера, днешният ред липсва. Сумата за Inverter In за 23.09–30.12 трябва да е 1079.74, ако се сравнява със същия прозорец.
- Отчетът за вчера показва на релетата „измерено“ със стойностите от приложението eWeLink.
- На другия ден след 00:30: един нов ден на реле („1 new, 98 unchanged“) и без Warning за промяна. Warning означава, че релето е поправило стар ден.

## Какво остава отворено

- Миграция 032, включването и импортът на NAS-а.
- History страницата не показва измерените дни, само телеметрията. Това е отделна задача, ако е нужна.
- Дали CoolKit брои WebSocket заявките в квотата си, още не е потвърдено. Архивът ги брои консервативно, по една на реле на ден.
