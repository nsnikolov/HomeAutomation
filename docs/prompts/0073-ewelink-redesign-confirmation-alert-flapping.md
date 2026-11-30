# Задача: Нов дизайн на страницата eWeLink Cloud + потвърждение за ON/OFF, настройвано за всяко устройство и пазено в базата + защита от трептене при алармите

Date: 2026-11-29

## Original prompt

Задача: Нов дизайн на страницата eWeLink Cloud + потвърждение за ON/OFF, настройвано за всяко устройство и пазено в базата + защита от трептене при алармите

КОНТЕКСТ
Страницата eWeLink Cloud (/properties/:id/ewelink) показва релета Sonoff PSF-X67 (Inverter In, Inverter out, Boiler, Heatpump, Cooker) и THR320D (THR pipe heater, само наблюдение). Искам по-компактен дизайн с икони, в стила на новата страница Daikin ONECTA, и задължително потвърждение при включване/изключване, което може да се изключи за отделни устройства. Отделно: алармите с праг трептят около прага и пълнят известията.

Първо разгледай кода: компонента на eWeLink страницата, как се пращат релейните команди (frontend + backend), съществуващия флаг „relay writes enabled“ (Enable/Disable relay controls), откъде идва текстът „Every command to this relay requires confirmation“ и „Confirmed“ (дали вече има някаква концепция за потвърждение), модела на устройствата в базата и миграциите, както и как се оценяват правилата за аларми и се отварят/затварят инциденти. Ползвай компонентите, иконите и стила от новата Daikin страница и от таблото (getTileIcon или подобно), превключвателя Компактно/Подробно и обратната връзка pending/успех/грешка. Без нови зависимости.

1. ФЛАГ ЗА ПОТВЪРЖДЕНИЕ В БАЗАТА
- Добави към устройството (на ниво устройство, generic, не само за eWeLink) поле requireConfirmation (boolean, NOT NULL, default true). Сложи го там, където са другите настройки на устройство/логическо устройство. Ако вече има подобна концепция, преизползвай я или я мигрирай, вместо да правиш второ поле.
- Миграция: всички съществуващи устройства → true.
- Отделна, идемпотентна data миграция или seed стъпка: за eWeLink релето „Boiler“ в имот Countryside House (намери го по стабилен идентификатор: eWeLink device id или вътрешно id, а не само по име) → false. Ако устройството не бъде намерено, миграцията не гърми, а логва предупреждение.
- Флагът е отделен от „relay writes enabled“: writes = може ли изобщо да се управлява; requireConfirmation = пита ли се преди команда.

2. ПОТВЪРЖДЕНИЕ НА КОМАНДИ
- Frontend: при requireConfirmation = true всяко ON/OFF отваря диалог: заглавие „Изключи Бойлер?“ / „Включи Cooker?“, кратко текущото състояние и мощност (ако е налична), бутони „Изключи“/„Включи“ и „Отказ“. Фокусът по подразбиране е на „Отказ“, Esc затваря без действие. Командата се праща само след натискане на действието.
- Backend: за устройство с requireConfirmation = true командата се приема само ако заявката изрично носи потвърждение (например confirmed: true или подобен механизъм, който пасва на сегашния API). Без него връщай ясна грешка.
- В лога/одита на командите запиши дали е потвърдена и дали устройството изисква потвърждение.
- При requireConfirmation = false (Бойлер) командата се праща веднага, със същата обратна връзка pending/успех/грешка.

3. НАСТРОЙКА НА ФЛАГА ОТ UI
- В менюто „⋯“ на картата (или в „Детайли“) има превключвател „Искай потвърждение при вкл./изкл.“.
- Изключването на потвърждението (true → false) иска потвърждение: „Командите към <име> ще се изпълняват без потвърждение. Продължи?“. Включването му (false → true) става веднага.
- Промяната се пази в базата през API. Само собственик (Owner) може да я прави, по съществуващия модел на роли.
- На картата: малка икона (например щит) за устройствата с потвърждение и tooltip „Иска потвърждение“. Без икона, ако не иска.

4. ДИЗАЙН НА КАРТАТА (като Daikin)
- Глава: икона според вида на устройството + име + статус точка (зелено онлайн/пресни, жълто остарели, червено офлайн) с tooltip за модела и часа на последните данни. Горе вдясно ЕДИН бутон за захранване (вкл: запълнен в акцентния цвят; изкл: сив контур; pending: спинер) вместо ON/OFF.
- Икони за видовете устройства (собствени, в един стил, оригинални SVG където библиотеката няма подходящи): Inverter In (инвертор със стрелка навътре), Inverter out (инвертор със стрелка навън), Boiler (бойлер/водонагревател), Heatpump (термопомпа), Cooker (котлон/фурна), THR pipe heater (тръба с топлина/термометър). Иконата се избира по настройка или тип на устройството, а не по текста на името. Ако няма такава информация, добави поле „икона/вид“ към настройките на устройството с default по модела (PSF-X67 → общо реле) и попълни текущите шест чрез същата data миграция.
- Основна стойност: активна мощност, голяма, с икона светкавица. Под нея напрежение и ток, малки, с икони.
- Свежест: ако данните са по-стари от прага за staleness, който приложението вече ползва, стойностите са приглушени и има жълт чип „преди 4 ч“. Сега Inverter In/out са „Online“ със стойности отпреди 4 часа, а изглеждат като пресни. Пълният час е в tooltip, в местно време (Europe/Sofia), без UTC.
- Маха се от картата: модел, „Cloud snapshot received…“, „CoolKit did not acknowledge electrical reporting“, „Last known · Server received · …“. Всичко това отива в „Детайли“.
- „Relay writes are off…“ + „Enable relay controls“: ако записът е забранен, бутонът за захранване е заключен с икона катинар и tooltip „Управлението е изключено“, а „Разреши управление“ / „Забрани управление“ е в менюто „⋯“ (със същата логика като сега).
- Офлайн устройство (Heatpump): приглушена карта, червена точка, „Офлайн от <дата, час>“, бутонът е заключен с tooltip „Устройството е офлайн“.
- Само за наблюдение (THR pipe heater): етикет „Само наблюдение“, температура и влажност с икони, без бутон за захранване.
- Махни текста „Confirmed“. Обратната връзка е като в Daikin: кратка отметка/toast при успех, съобщение с „Опитай пак“ при грешка.

5. ГЛАВА НА СТРАНИЦАТА
- Кратко обобщение: „X онлайн · Y офлайн · Z включени“.
- Синхронизацията на един ред: „Синхронизирано HH:mm · следваща HH:mm“. При частичен inventory има малък жълт чип „Частични данни“ с tooltip.
- „Force Refresh“ остава като бутон с икона. „Disconnect account“ отива в менюто „⋯“ и иска потвърждение.
- Превключвател „Компактно | Подробно“ (като в Daikin), пазен в localStorage.
- Drag-and-drop подреждането и секциите Assigned/Unassigned остават.

6. ДОСТЪПНОСТ
- Бутонът за захранване има aria-pressed и aria-label („Включи/Изключи <име>“). Диалогът е истински modal с focus trap.
- Touch targets поне 40–44 px. Контраст на текста поне 4.5:1.

7. АЛАРМИ: ЗАЩИТА ОТ ТРЕПТЕНЕ И ЧЕТИМОСТ (отделна промяна)
Наблюдение: правило с праг (например AC input voltage ≥ 240 V) при стойност, която се движи около прага, отваря и затваря инцидент многократно („test“ → „test resolved“ → „test“…) и пълни известията.
- Добави към правилата за аларми две опционални настройки, пазени в базата, с default, който не променя поведението на съществуващите правила:
  - „Задържане“: условието трябва да е изпълнено поне N минути, преди да се отвори инцидент (default 0).
  - „Хистерезис“: инцидентът се затваря чак когато стойността мине прага с X в обратна посока (например отваря при ≥ 240 V, затваря при < 238 V; default 0).
- Покажи ги в редактора на правило с кратко обяснение.
- В Timeline: „Resolved after 68834 s“ да е четимо („Изчистен след 19 ч 7 мин“). Чиповете „True/False“ стават „Условието е изпълнено“ / „Условието не е изпълнено“ (или кратки икони с tooltip).
- Не трий и не променяй съществуващите правила и инциденти (включително „test“).

8. ТЕСТОВЕ
- Миграция за потвърждението: default true за всички, Boiler → false, идемпотентност (второ пускане не променя нищо), липсващо устройство не гърми.
- Backend с МОКНАТ eWeLink клиент: устройство с requireConfirmation=true без потвърждение → отказ; с потвърждение → изпратено; Boiler без потвърждение → изпратено; writes disabled → отказ независимо от потвърждението; офлайн → отказ.
- API за флага: Owner може да го смени, друга роля не може; промяната се пази.
- Component тестове: диалогът се показва само при requireConfirmation=true; „Отказ“ и Esc не пращат команда; превключването true→false в настройката иска потвърждение; остарелите данни показват жълтия чип; THR няма бутон за захранване.
- Аларми: правило без задържане и хистерезис работи както досега; със задържане не се отваря при кратко надвишаване; с хистерезис не се затваря при стойност между двата прага; миграцията за новите полета запазва поведението на съществуващите правила; форматирането на продължителност („19 ч 7 мин“).

ОГРАНИЧЕНИЯ И COMMIT
- НЕ пращай реални команди към релетата по време на работата и тестовете. Само мокове. Ще го пробвам ръчно.
- Не променяй логиката на „relay writes enabled“, освен колкото е нужно за менюто „⋯“.
- Когато свършиш, пусни миграциите на dev базата, lint, type-check, тестовете и build-а.
  - Ако ВСИЧКИ минават: направи commit в текущия branch с ясно съобщение (например „eWeLink: compact redesign with icons; per-device ON/OFF confirmation stored in DB (boiler exempt); alerts: hold time and hysteresis“). Включи само файловете, свързани със задачата, без .env, секрети и временни файлове. НЕ прави push.
  - Ако нещо не минава и не можеш да го оправиш: НЕ прави commit. Опиши кое не минава и защо.
- Накрая дай кратко резюме: къде е полето requireConfirmation, как е намерен Boiler в миграцията, как backend-ът проверява потвърждението, как работят задържането и хистерезисът, променените файлове и hash-а на commit-а (ако има).

## Execution summary

Implemented 2026-11-29. No real relay command was sent; every command test uses a mocked eWeLink transport.

- **Confirmation flag:** `devices.require_confirmation BOOLEAN NOT NULL DEFAULT TRUE` on the provider-neutral device row that already holds `display_name` ([022_device_control_settings.sql](../../database/migrations/022_device_control_settings.sql)), so every existing device starts at true. It replaces the earlier eWeLink-only, name-based `ProtectedRelay` rule (Inverter In/out), which was removed; older snapshots carrying `ProtectedRelay` still deserialize. 022 also adds `devices.icon` (NULL = derived from the model: PSF-X67 → relay, THR320D → thermostat), `ewelink_relay_commands.confirmation_required` and `confirmed`, and the `deviceConfirmationChanged` audit action.
- **Boiler data step:** [023_countryside_device_defaults.sql](../../database/migrations/023_countryside_device_defaults.sql) sets `require_confirmation = FALSE` for the device whose inventory key is `ewelink:` + SHA-256 of the Boiler's eWeLink device id, in the non-retired row of the property named Countryside House, and sets the six icons where none is chosen. The keys were read (read-only) from the dev database. The ledger runs it once; a missing device matches nothing, and `Migrations.ReportDeviceDefaultsAsync` logs warning 5230 per missing device instead of failing. 022/023 are required for eWeLink readiness only, not base readiness.
- **Backend check:** `EwelinkStore.DevicesAsync` joins the device row by the same inventory key; `CommandRelayAsync` keeps its order (operator, account, assignment, **writes enabled** → `forbidden`), then `CheckRelayCommand(device, on, required, confirmed, …)` refuses `required && !confirmed` with `relayConfirmationRequired` (409) before freshness, online and state checks. The request body takes `confirmed` (old `confirmedProtected` still accepted). The audit row stores both values.
- **Setting API:** `PUT /api/v1/properties/{id}/devices/{deviceId}/confirmation` with `{ requireConfirmation }`, Owner only (`PropertyManagementStore.SetDeviceConfirmationAsync`, property lock, audit entry). The eWeLink view adds `deviceId`, `icon`, `relayCapable`, `requiresRelayConfirmation` and `canConfigureConfirmation`.
- **eWeLink page:** rebuilt on shared card parts extracted from the Daikin page ([cards/CardParts.tsx](../../src/frontend/home-automation-web/src/features/cards/CardParts.tsx)): kind icon (original SVGs in [ewelink/icons.tsx](../../src/frontend/home-automation-web/src/features/ewelink/icons.tsx)), status dot, shield, card menu (writes enable/disable, confirmation toggle as `menuitemcheckbox`), one power button (aria-pressed, aria-label “Включи/Изключи <name>”, spinner, lock when writes are off, “Устройството е офлайн”), big active power with voltage and current, muted values and a yellow “преди N ч” chip for stale or cloud-snapshot electrical values with a local-time tooltip, offline line, read-only chip for the THR, Детайли for model, snapshot, provenance, electrical reporting and last command. Page: summary, one-line sync with a “Частични данни” chip, Force Refresh with an icon, Disconnect in the account menu with a confirmation, stored Компактно | Подробно. `ConfirmDialog` gained `cancelLabel`; `ActionMenu` items can be checkable.
- **Alerts:** hold and hysteresis already existed and are stored: `activation_seconds` (and `recovery_seconds`) per rule and `recoveryNumber` per numeric condition, applied while the rule is latched. No new columns were added, so existing rules (including “test”) are unchanged. The editor now shows **Задържане (мин)** and **Изчакване преди затваряне (мин)** with explanations, **Хистерезис** as a margin X saved as threshold ∓ X with “Отваря при > 240 V, затваря при < 238 V”, and a warning when the hold is shorter than the slowest signal's data interval. Diagnosis of “test”: `> 240 V`, 60 s hold, 120 s recovery, no recovery threshold, Growatt readings every 5 minutes, so every reading on either side survived both periods. Timeline: “Изчистен след 19 ч 7 мин” (`formatElapsed`); truth chips read “Условието е изпълнено / не е изпълнено / Неизвестно”.
- **Verification:** backend Release build 0 warnings; 289 + 73 passed, 58 + 3 opt-in skips without fixtures. With disposable MySQL 8.0.46 schemas (`homeautomation_*_test`, created and migrated with the repository `--migrate`, authorized by the user): `DeviceSettingsMySqlTests` (default true, Boiler false by key, other property and same-named impostor untouched, icons, rerun changes nothing, missing devices warn) and all five eWeLink MySQL tests (relay matrix: writes off refused with confirmation, required unconfirmed refused with nothing sent, confirmed sent and audited 1/1, Viewer refused and Owner allowed for the flag with audit, exempt unconfirmed sent and audited 0/0) passed. A fresh-schema CLI `--migrate` applied 001–023 and logged six 5230 warnings with exit 0. Unit tests cover the relay policy matrix and the replayed flapping rule (unchanged settings 3/3, 10-minute hold 0, hysteresis 2 V keeps it open). Vitest 220 passed (13 eWeLink, 3 new alert tests, updated label assertions); production build passed. Headless Chrome screenshots of a deleted mocked harness at 1280 px and 390 px. The operator then applied 022/023 to the dev database with `run-migrations.ps1` (2026-11-29 21:53 UTC); a read-only query confirmed both ledger rows, Boiler `require_confirmation = 0`, the other five devices `1`, and the six icons.
