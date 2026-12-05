# Локално четене на климатиците Daikin по LAN с резервен облак (ONECTA)

Date: 2026-12-05

## Original prompt

Задача: локален източник само за четене за климатиците Daikin с класическия HTTP API (Sturgel Kitchen и Sturgel Room 1), като ONECTA облакът остава резервен източник, когато локалната връзка не е достъпна. VPN до Стъргел още няма, така че backend-ът често няма да вижда локалната мрежа. Това е нормално състояние, не грешка.

КОНТЕКСТ (проба в LAN-а в Стъргел, 2026-12-05, мрежа 192.168.0.0/24)
- Скриптовете и резултатите са в `tools/lan-probe/` (ако още са в корена на репото, премести ги там).
- Sturgel Kitchen (192.168.0.110) и Sturgel Room 1 (192.168.0.121): `type=aircon`, фърмуер `4_2_303`. Отговарят на UDP discovery (порт 30050, `DAIKIN_UDP/common/basic_info`) и на HTTP GET без автентикация:
  - `/common/basic_info`: `name` (URL-кодирано, напр. `Sturgel%20Kitchen`), `id`, `mac`, `ver`, `pow`, `err`...
  - `/aircon/get_control_info`: `pow=0|1`, `mode` (0/1/7 auto, 2 dry, 3 cool, 4 heat, 6 fan), `stemp` (°C или `M`/`--`), `f_rate` (`A` auto, `B` quiet, `3`–`7`), `f_dir`, `shum`...
  - `/aircon/get_sensor_info`: `htemp` (стайна °C), `hhum` (`-` = няма), `otemp` (външна °C, `-` = няма), `err`, `cmpfreq` (`999` = не се поддържа).
  - `/aircon/get_model_info`: `elec=0` (няма мерене на ток), `en_frate=1`, `en_fdir=1`.
  - `/aircon/get_week_power`: `today_runtime` (минути работа от полунощ).
- Sturgel Big Room (192.168.0.113) и Sturgel Small room 2 (192.168.0.122): `type=GPF`, `protocol=DGC`. Всички API пътища връщат 404. Само облак.
- Altherma (192.168.0.107, BRP069A78): `/mca` WebSocket връща 404. Само облак.
- Отговорът на климатика няма собствен timestamp, значи времето на наблюдение е времето на получаване (съществуващата провенанс `serverReceived` / `timestamp_source`).
- Съществуващ код: `src/backend/HomeAutomation.Infrastructure/Daikin/` (DaikinService, DaikinMapping, DaikinStore, DaikinOptions), `HomeAutomation.Api/DaikinWorker.cs`, `DaikinService.TelemetryFor(...)` за метриките. Провери и преизползвай модела на телеметрията, източниците (`source`) и правилото за предпочитан поток при логическите устройства (като `tuya-sensor-report` преди `tuya`).

ИЗИСКВАНИЯ

1. Нов адаптер `daikin-local` (Infrastructure), само за четене
- Само GET към `/common/basic_info`, `/aircon/get_control_info`, `/aircon/get_sensor_info` и по избор `/aircon/get_week_power`. НИКАКВИ `set_*` заявки. Добави тест, който проверява, че клиентът не може да прати друг път или метод.
- Само към изрично конфигурирани адреси от частни мрежи (RFC 1918). Без следване на redirect-и, timeout 3 s, ограничен размер на отговора (напр. 8 KB), парсване на `key=value` с отхвърляне на невалидни стойности.
- Конфигурация (обикновена, не тайна): `DaikinLocal:Enabled` (default false), `DaikinLocal:PollSeconds` (default 60, граници 15–900), `DaikinLocal:Devices` = списък от `{ Host, DeviceId }`, където `DeviceId` е съществуващото вътрешно устройство (или ONECTA идентичност, ако така е по-естествено в кода). Връзката е изрична: никакво автоматично съпоставяне по име. При всеки успешен `basic_info` сравни `name` с името на устройството. При разлика пиши warning веднъж и не пиши телеметрия от този адрес, докато не съвпадне (защита срещу сменен DHCP адрес).
- Съпоставяне: `pow` → `SwitchOn`; `mode` → `OperatingMode` със същите стойности, които ползва ONECTA (провери `DaikinMapping`); `stemp` → `TargetTemperature`; `htemp` → `Temperature`; `otemp` → `OutdoorTemperature`; `hhum` → `Humidity` само ако е число; `f_rate` → `FanSpeed` в същата скала/представяне като ONECTA (ако няма чисто съответствие, запиши суровата стойност като статус и го опиши); `err` → флаг за грешка. Липсващи стойности (`-`, `--`, `M`) остават липсващи, никога 0.
- Записва се в съществуващия telemetry store със source `daikin-local` и `timestamp_source = serverReceived`, към същото вътрешно устройство и endpoint, като ONECTA. ONECTA продължава да пише под своя source без промяна.

2. Worker и резервен облак
- Отделен `DaikinLocalWorker`, по една заявка на устройство, без паралелни заявки към един адрес. При неуспех: експоненциален backoff до 5 мин на устройство, без да спира другите.
- Недостъпна локална връзка НЕ означава, че устройството е offline. Тя само прави локалния източник „недостъпен“. Не пиши offline/connectivity телеметрия от локалния адаптер при мрежова грешка.
- Без VPN backend-ът няма да вижда 192.168.0.x. Тогава логвай едно информационно съобщение при смяна на състоянието (достъпно ↔ недостъпно), не на всяка заявка.
- ONECTA поллингът, квотата, ръчните команди и потвърждението остават каквито са. Не намалявай ONECTA честотата в тази задача.

3. Кой източник се показва
- Live изглед (Daikin страница, табло, наличност): за всяка метрика на устройството се показва най-прясната стойност от източник, който е в рамките на своята свежест. `daikin-local` е свеж до `2 × PollSeconds + 30 s`, ONECTA с досегашното правило. При равни условия предпочитай локалния. Ако локалният е стар или недостъпен, се показва ONECTA без грешка за потребителя.
- В картата на устройството покажи източника до времето: „Локално · преди 20 s“ или „Облак · преди 6 мин“, с tooltip защо (напр. „локалната връзка не е достъпна“). Стил като останалите провенанс маркировки.
- Алармите и автоматизациите трябва да виждат същата стойност като live изгледа. Провери как сега се избира сигналът при повече от един source за една и съща метрика и го направи консистентно. Ако промяната е рискована, остави текущото поведение и го опиши в резюмето.
- История и rollups: добави hold за `daikin-local` (`2 × PollSeconds + 30 s`) в таблицата с hold-овете. За логическите устройства ONECTA остава предпочитаният поток засега (за да няма дупки в историята, когато няма VPN). `daikin-local` е алтернативен поток, избираем в History. Опиши в документацията как по-късно да стане предпочитан.

4. Документация
- Нов `docs/integrations/daikin-local.md`: резултатите от пробата (кои модули поддържат локален API и кои не), съпоставянето на полетата, конфигурацията, поведението при липса на VPN, препоръка за DHCP резервация на адресите в рутера, и че командите (`set_control_info`) са съзнателно извън обхвата.
- Обнови `docs/AI_HANDOFF.md`, `docs/prompts/README.md` (ред за този промпт) и, ако е нужно, `docs/architecture/05-integrations.md` и ADR 0004 (облакът остава основен, локалното е допълнителен източник).

ТЕСТОВЕ (само с мокове: без реални HTTP заявки към устройства)
- Парсване на реалните отговори от контекста по-горе, включително `-`, `--`, `M`, `999`.
- Само разрешени GET пътища; отказ за не-частен адрес; отказ при redirect; ограничение на размера.
- Разминаване на `name` → не се пише телеметрия, warning веднъж.
- Резервен облак: локалният недостъпен или стар → показва се ONECTA; локалният свеж → показва се локалният; недостъпността не прави устройството offline.
- Backoff и логване само при смяна на състоянието.
- Пусни lint, type-check, тестовете и build-а (backend и frontend).

ОГРАНИЧЕНИЯ И COMMIT
- НЕ пращай команди към устройствата, нито локално, нито през ONECTA. Не включвай `DaikinLocal:Enabled` в споделена конфигурация. Покажи в резюмето как се включва с User Secrets.
- Не очаквам миграция. Ако все пак трябва, нова номерирана миграция и прилагане с `run-migrations-with-backup.ps1`. Ако не можеш да я приложиш, напиши командата в резюмето.
- Запиши резултата в `prompt-results/` по правилото от CLAUDE.md.
- Накрая: как да включа локалния източник за Kitchen и Room 1 (точните User Secrets), как да проверя, че работи, когато съм в Стъргел, и какво ще видя без VPN; променените файлове и hash-а на commit-а.

Ако тестовете минат, направи commit.

## Execution summary

- Read-only `daikin-local` adapter (`Infrastructure/DaikinLocal`): GET-only client for four fixed read paths on configured RFC 1918 IPv4 addresses (no redirects, 3 s, 8 KB), `key=value` parser, mapping to the ONECTA spellings, name check against the device, `DaikinLocalWorker` with per-device back-off up to 5 minutes and state-change logging. Samples go to the same device and endpoint under source `daikin-local` with `serverReceived` provenance; device state and connectivity are never written. Off by default; no migration.
- One selection rule (`SourceSelection.Pick`: newest in-window reading, local on a tie) for `/state`, the dashboard, alerts and automation triggers, and the Daikin page, whose cards show „Локално · преди 20 s“ / „Облак · преди 6 мин“ with the reason. `daikin-local` hold `2 × PollSeconds + 30 s`; ONECTA stays the preferred history; the History page offers **Поток**.
- Probe scripts moved to `tools/lan-probe/` (results ignored by Git). Docs: [Daikin local LAN source](../integrations/daikin-local.md), integrations overview, ADR 0004 addendum, handoff. See [result](../../prompt-results/0086-daikin-local-lan-with-cloud-fallback-result.md).
