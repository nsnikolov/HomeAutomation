# Задача: Консумация за деня досега (kWh) за eWeLink релетата, обновявана на около 15 минути

Date: 2026-11-30

## Original prompt

Задача: Консумация за деня досега (kWh) за eWeLink релетата, обновявана на около 15 минути

КОНТЕКСТ
На страницата eWeLink Cloud (/properties/:id/ewelink) релетата PSF-X67 (Inverter In, Inverter out, Boiler, Heatpump, Cooker) показват моментна мощност, напрежение и ток. Искам на всяка карта да се вижда и консумацията от полунощ (местно време Europe/Sofia) до момента. Достатъчно е да се обновява на около 15 минути.

1. ПРОВЕРКА НА ИЗТОЧНИКА (първо)
- Провери в суровия отговор на eWeLink/CoolKit за тези устройства (и в документацията/кода на адаптера) дали има измерена енергия: дневни/часови/месечни kWh, история на консумацията или брояч на енергия (например полета от типа dayKwh, monthKwh, hundredDaysKwh, oneKwh, kwhHistories, или отделна заявка за статистика).
- Ако има: ползвай нея. Това е измерената стойност от устройството и се предпочита.
- Ако няма или устройството не я поддържа: изчислявай оценка чрез интегриране на записаните стойности за активна мощност във времето. Ако в History вече има такава логика („Estimated energy integrated from power readings“), преизползвай я, без да пишеш нова. Маркирай резултата като оценка.
- Имай предвид, че при тези устройства има „CoolKit did not acknowledge electrical reporting“ и стойностите на мощността понякога са стари с часове. Оценката трябва да знае какъв процент от деня е покрит с пресни данни.
- Опиши в резюмето какво е намерено и какво се ползва за всяко устройство.

2. ОБНОВЯВАНЕ И СЪХРАНЕНИЕ
- Стойността се изчислява или чете най-много веднъж на 15 минути на устройство, в рамките на съществуващия poll цикъл или с отделен лек таймер. Без допълнителни заявки към eWeLink по-често от това. Спазвай съществуващите ограничения на заявките.
- Пази резултата в базата (например device, date, kwh, source = measured|estimated, coverage %, updatedAt), за да не се смята при всяко зареждане на страницата и да е наличен за History/Energy по-късно.
- Денят започва в 00:00 местно време (Europe/Sofia), включително при смяна на часа.

3. UI НА КАРТАТА
- Нов ред под мощността: икона (светкавица/брояч) + „Днес: 3.42 kWh“.
- При оценка: малък чип „оценка“ с tooltip „Изчислено от моментната мощност · покритие 78% от деня · обновено 23:45“.
- При измерена стойност: tooltip „Измерено от устройството · обновено 23:45“.
- Ако няма достатъчно данни: „Днес: —“ с tooltip защо.
- Времената са в местно време, без UTC.
- В главата на страницата, ако е лесно: сума за деня на всички релета (без Inverter In/out, ако двойното броене е проблем: например Inverter out и консуматорите зад него). Ако не е ясно кои да се сумират, не прави сума, а го спомени в резюмето.

4. ТЕСТОВЕ
- Измерена стойност от eWeLink се показва с правилния източник.
- Оценка: интегриране при равномерни данни, при дупки в данните (покритието намалява), при стари данни.
- Нулиране в полунощ местно време, включително ден със смяна на часа.
- Не се правят заявки по-често от на 15 минути (мок с време).
- Component тест: показване на „Днес: X kWh“, чип „оценка“, „—“ при липса на данни.
- Пусни миграциите на dev базата, lint, type-check, тестовете и build-а.


ОГРАНИЧЕНИЯ И COMMIT
- Само четене. НЕ пращай команди към релетата.
- Не променяй управлението и потвърждението на релетата.
- Опитай да приложиш миграциите на dev базата сам. Ако не можеш (няма достъп, нужна е ръчна стъпка), НЕ чакай потвърждение от мен. Продължи и в резюмето напиши точната команда, с която да ги приложа.
- Пусни lint, type-check, тестовете и build-а.
  - Ако минават: направи commit веднага, без да питаш и без да чакаш потвърждение за миграциите. Commit в текущия branch с ясно съобщение (например „eWeLink: today's energy (kWh) per relay, measured or estimated, refreshed every 15 min“). Включи само файловете, свързани със задачата, вкл. миграциите, без .env, секрети и временни файлове. НЕ прави push.
  - Ако нещо не минава и не можеш да го оправиш: НЕ прави commit. Опиши кое не минава и защо.
- Накрая дай кратко резюме: какъв източник се ползва за всяко устройство (измерено/оценка), как се пази в базата, дали миграциите са приложени (ако не, командата за тях), честотата на обновяване, променените файлове и hash-а на commit-а (ако има).

## Execution summary

Implemented 2026-11-30. Read-only: no relay or device command, relay control and confirmation unchanged, no eWeLink request added.

- **Source check:** the adapter's documented CoolKit protocol for UIID 5/32 (PSF-X67) lists `oneKwhData` and `hundredDaysKwhData`. Daily history is returned only after a `hundredDaysKwh` request is sent to the device, which the read-only adapter never sends (it sends only `uiActive`). The 23.11 inventory diagnostics show `switch`, `power`, `voltage`, `current` plus 31–34 further fields whose names are not logged, and no verified passive daily or lifetime counter. So **all five PSF-X67 relays (Inverter In, Inverter out, Boiler, Heatpump, Cooker) use the estimate**; THR320D reports no power and shows no row. A device `Energy` counter series, if any provider ever records one, is used as **measured** in preference.
- **Estimate:** History's existing day buckets (`ITelemetryHistory`, `HistoryResolution.Day`, migration 017 rollups) are reused unchanged: active power integrated over covered time (`EstimatedPositiveWh`), coverage = covered seconds / elapsed seconds of the local day. Each power report covers until the next one or at most the 2-minute eWeLink electrical hold, so stale hours-old values never count. Only device-originated power reports (WebSocket, background windows) are stored as telemetry; HTTP snapshots are not, so coverage depends on live reporting.
- **Storage:** `device_energy_days` (migration 025, optional for readiness): `device_id`, `property_id`, `local_date`, `source` (measured/estimated/none), `kwh` (covered time only, never extrapolated), `status` (measured/estimated/incomplete/noData), `coverage`, `covered_seconds`, `elapsed_seconds`, `day_start_utc`/`day_end_utc` (23/25 h on DST days), `computed_at_utc`; primary key (device, local_date).
- **Refresh:** `DeviceEnergyWorker` (`DeviceEnergy:RefreshMinutes`, default and minimum 15) recomputes today at most once per 15 minutes per device, and yesterday once more after the local midnight so its final value is kept. It reads only the database. The rollup worker that materializes History also runs every 15 minutes, so a value can lag up to about 30 minutes.
- **UI:** each power-reporting eWeLink card shows **Днес: X kWh**; estimates carry an **оценка** chip with “Изчислено от моментната мощност · покритие N% от деня · обновено HH:mm”, measured values “Измерено от устройството · обновено HH:mm”. Below 50% coverage (`MIN_ESTIMATE_COVERAGE`) or without data it shows **Днес: —** with the reason and the partial value in the tooltip. Times are property-local.
- **No page total:** the wiring between Inverter In/out and the other relays is not recorded, so a total could double count; none was added.
- **Migrations:** not applied to the dev database. The runtime account is DML-only and the `home_migrator` password is not stored; the root account was not used on the real database. Apply 024 and 025 with `.\run-migrations.ps1` from the repository root (it asks for the home_migrator password and restarts the backend). No grant change is needed.
- **Verification:** backend Release build 0 warnings; 300 + 73 passed. Disposable MySQL 8.0.46 schemas migrated by the real `--migrate` CLI to 025: `DeviceEnergyTests` (uniform 600 W → 3.6 kWh at 100% coverage; a 2-hour hole → 4 h 1 min covered and incomplete; one stale reading → 2 minutes, under 1%; a counter → 3.42 kWh measured; no recompute within 15 minutes, recompute at 15; a new day after local midnight and yesterday finalized once) and the eWeLink, device-settings and heat-pump MySQL suites, 18 passed. Pure tests cover the measured/estimated/none choice and 23/24/25-hour days. Vitest 225 passed (measured tooltip, estimate chip with coverage, “—” for low coverage, no data and not yet computed, no row without power); production build passed.
