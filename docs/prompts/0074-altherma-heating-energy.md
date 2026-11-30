# Задача: Консумация на ток (и евентуално произведена топлина / COP) за термопомпата Altherma – съхранение, агрегиране и показване в popup

Date: 2026-11-29

## Original prompt

Задача: Консумация на ток (и евентуално произведена топлина / COP) за термопомпата Altherma – съхранение, агрегиране и показване в popup

КОНТЕКСТ
От ONECTA за термопомпата (Altherma, mainZone) вече получаваме данни за консумация на ток за отопление в kWh, които не ползваме. Идват като три масива в consumptionData (electrical → heating):
- d: 24 стойности
- w: 14 стойности
- m: 24 стойности
Предполагаемо тълкуване (НЕПОТВЪРДЕНО, взето от скрипт в ioBroker форума):
- d = вчера и днес, по 12 двучасови интервала (00:00–02:00, 02:00–04:00, …);
- w = две седмици по дни;
- m = две години по месеци.
Инвентарът от реалното четене на ONECTA (22.11) е в репото. Провери в документацията/скриптовете там. Всичко е САМО ЗА ЧЕТЕНЕ: никакви команди към термопомпата.

1. ПРОВЕРКА НА ДАННИТЕ (първо)
- Прегледай суровия отговор на ONECTA за Altherma (запазения инвентар и/или това, което адаптерът вече получава при обичайния poll) и намери ВСИЧКИ масиви в consumptionData и подобни полета.
- Провери специално дали има данни за ПРОИЗВЕДЕНА ТОПЛИНА (например ключ, различен от electrical, или heating energy/produced). На самото тяло (MMI) такава информация има. Провери дали облакът я дава.
  - Ако я има: включи я по същия начин като консумацията и изчислявай COP = топлина / ток за всеки интервал (ако токът е 0 или липсва, COP е „—“).
  - Ако я няма: НЕ изчислявай и не измисляй COP. В UI покажи кратка бележка „Произведената топлина не е налична от облака (нужен е локален достъп: Modbus/P1P2/ESPAltherma)“. Структурата на данните да позволява топлината да се добави по-късно от друг източник.
- Опиши в резюмето точните пътища и какво е намерено.

2. СЪХРАНЕНИЕ В БАЗАТА
- d покрива само вчера и днес, затова за последната седмица по 2 часа трябва да се пази история. При всеки обичаен poll (без нови заявки извън сегашния 15-минутен цикъл) записвай стойностите в нова таблица, например heatpump_energy_slots: device, kind (electrical_heating / heat_produced), resolution (2h / day / month), start (local slot start, пази и UTC), value_kwh, source_array, updated_at.
- Upsert по (device, kind, resolution, start). Интервалите на днешния ден се обновяват при всеки poll. Вчерашните остават последната получена стойност. Без двойно броене.
- Backfill от w (дни, 14 дни назад) и m (месеци) при първото пускане и при всеки poll (upsert).
- Интервалите са в местно време на имота (Europe/Sofia). Обработи смяната на часовото време (DST) и полунощ: денят на смяната може да има 11 или 13 двучасови интервала спрямо UTC, или Daikin да брои иначе. Провери и документирай.
- Всяка стойност пази флаг „предварителна“ (текущият, още незатворен интервал/ден).

3. API ЗА ЧЕТЕНЕ
- Endpoint например GET /properties/:id/devices/:deviceId/heatpump-energy?resolution=2h|day|week&from=&to=
  - 2h: от таблицата с 2-часови интервали (последните 7 дни по подразбиране);
  - day: сума по дни от 2h, а за по-стари дни от w;
  - week: сума по седмици (понеделник–неделя) от дневните стойности.
- Връща ток, топлина (ако има), COP (ако има), сума за периода и флаг „предварителна“.

4. UI: POPUP ОТ КАРТАТА НА ТЕРМОПОМПАТА
- На страницата Daikin ONECTA, в картата на Heatpump („Само наблюдение“), добави бутон с икона (графика/светкавица) „Консумация“ до „История на водата“. Той отваря popup/drawer (същия стил като другите диалози).
- В „Подробно“ изгледа на страницата бутонът се вижда и показва кратко обобщение под него: „днес X kWh · вчера Y kWh · 7 дни Z kWh“.
- В popup-а:
  - превключвател „2 часа | Ден | Седмица“; период по подразбиране: последните 7 дни (за Седмица: последните 8 седмици);
  - стълбова диаграма на консумацията в kWh. Ако има топлина: втора серия до нея и COP като линия на втора ос или като число над стълба;
  - предварителните интервали са с по-светъл/щрихован стълб и tooltip „Предварителна стойност“;
  - отгоре сумите за периода (ток, топлина, среден COP, ако има);
  - tooltip на всеки стълб: интервал в местно време (например „29 Nov, 14:00–16:00“), kWh, COP;
  - ползвай графичната библиотека, която приложението вече ползва (Energy/History). Без нова зависимост.
- Временно, докато тълкуването не е потвърдено: в popup-а има малък раздел „Проверка на данните“ (сгъваем), който показва суровите масиви d/w/m с предполагаемите етикети (дата/интервал) до всяка стойност, за да ги сравня с приложението Onecta. Сложи го зад флаг/константа, лесна за махане.

5. ТЕСТОВЕ
- Парсване на d/w/m с fixtures от реалния инвентар: правилни етикети на интервалите (вчера/днес по 2 часа, дни, месеци), с местно време.
- Upsert: повторен poll не дублира; днешният интервал се обновява; след полунощ „днес“ става „вчера“ правилно.
- DST: ден на смяна на часа (последната неделя на март/октомври) не губи и не дублира интервали.
- Агрегиране: 2h → ден → седмица (понеделник–неделя) дава същите суми.
- COP: изчислява се само при налична топлина; при ток 0 е „—“.
- Component тест: бутонът отваря popup; превключването 2h/Ден/Седмица сменя данните; бележката за липсваща топлина се показва, когато няма такива данни.
- Пусни миграциите на dev базата, lint, type-check, тестовете и build-а.

ОГРАНИЧЕНИЯ И COMMIT
- Само четене. НЕ пращай никакви команди към термопомпата и не отключвай блокировката на командите към Altherma.
- Без допълнителни заявки към ONECTA извън сегашния poll цикъл.
- Ако ВСИЧКИ проверки минават: направи commit в текущия branch с ясно съобщение (например „Altherma: store and show heating energy (2h/day/week) in a popup; COP if heat data is available“). Включи само файловете, свързани със задачата, без .env, секрети и временни файлове. НЕ прави push.
- Ако нещо не минава и не можеш да го оправиш: НЕ прави commit. Опиши кое не минава и защо.
- Накрая дай кратко резюме: какви масиви и пътища има в consumptionData, дали има данни за произведена топлина, как са етикетирани интервалите, новата таблица и endpoint, променените файлове и hash-а на commit-а (ако има).

## Execution summary

Implemented 2026-11-29/30. Read-only: no command to the heat pump, the Altherma command block is unchanged, and no ONECTA request was added (buckets ride on the existing 15-minute poll and its confirmation re-read).

- **Data found:** the saved 22.11 inventory ([daikin-altherma-capabilities.md](../integrations/daikin-altherma-capabilities.md)) returned only `managementPoints[mainZone].consumptionData.value.electrical` with `unit` = `kWh` and `heating.d` (24), `heating.w` (14), `heating.m` (24) of numbers or null (`d` starts with 0, `w` and `m` with null). No `thermal`, `gas`, `cooling` or `outputData`, no delivered heat and no COP. The open-source ONECTA client library documents `consumptionData.value.{electrical|gas|thermal}.{heating|cooling}.{d|w|m}` and a separate `outputData`, with every array holding the previous period first and the current one second (today at `d[12]`, this week at `w[7]`, January at `m[12]`). That differs from the forum assumption for `w` and `m`: they are last week + this week and last year + this year, not 14 rolling days or 24 rolling months.
- **Produced heat:** not available from the cloud for this unit, so COP is not computed and the dialog shows “Произведената топлина не е налична от облака (нужен е локален достъп: Modbus/P1P2/ESPAltherma)”. `thermal.heating` in kWh would be stored as `heatProduced` and enable COP (unverified mapping, never observed); the table's `kind` column also accepts a heat series from another source later.
- **Labels:** in the property zone, relative to the local date of the device's source time: `d[0..11]` yesterday 00:00–02:00 … 22:00–24:00, `d[12..23]` today; `w[0..6]` last week Mon–Sun, `w[7..13]` this week; `m[0..11]` last year Jan–Dec, `m[12..23]` this year. Null buckets and buckets that have not started are skipped; the open slot, day or month is preliminary. Daikin counts by local clock, so a DST day keeps twelve two-hour slots; in Europe/Sofia no boundary is skipped or repeated and the 02:00–04:00 slot lasts 1 h (last Sunday of March) or 3 h (last Sunday of October), as its UTC start/end record.
- **Table:** `heatpump_energy_slots` ([024_heatpump_energy.sql](../../database/migrations/024_heatpump_energy.sql)): `device_key`, `kind` (electricalHeating/heatProduced), `resolution` (2h/day/month), `local_start`, `start_utc`, `end_utc`, `value_kwh`, `preliminary`, `source_array`, `source_index`, `updated_at_utc`; primary key (device, kind, resolution, local_start) so every poll upserts and nothing is counted twice. Optional for readiness; storage failures are logged (6210) and never interrupt telemetry.
- **Endpoint:** `GET /api/v1/daikin/{property}/devices/{device}/heatpump-energy?resolution=2h|day|week&from=&to=&raw=` (property-membership route group, assigned heat pumps only): 2h from stored slots (default last 7 days), day = sum of a complete set of twelve 2-hour slots (or today's partial), otherwise the provider's `w` value, week = Monday–Sunday sums of the days (default last 8 weeks). Returns electrical kWh, heat and COP when available, totals and preliminary flags, and with `raw=true` the latest arrays with their labels. It lives under the existing Daikin route group rather than `/properties/:id/devices/:deviceId`.
- **UI:** a **Консумация** button next to the water history on the heat-pump card opens a modal (lazy 5 kB chunk) with **2 часа | Ден | Седмица**, bars (preliminary bars light and dashed, tooltip “Предварителна стойност”), interval tooltips in local time, totals, an accessible data table, the missing-heat note and the collapsible **Проверка на данните** raw view behind `SHOW_ENERGY_DIAGNOSTICS` in `features/daikin/energy.ts`. The detailed page view shows “днес X kWh · вчера Y kWh · 7 дни Z kWh” under the button.
- **Verification:** backend Release build 0 warnings; 296 + 73 passed (7 new pure tests: parsing with inventory-shaped fixtures, local labels, midnight rollover, both DST days, 2h → day → week sums and the `w` fallback, COP). The opt-in MySQL test (upsert without duplicates, open slot updated, yesterday closed after midnight under the same keys, day aggregation, property scoping) passed on a disposable, freshly migrated MySQL 8.0.46 schema. Vitest 223 passed (popup and resolution switching, missing-heat note, heat and COP, detailed summary, labels); production build passed. A temporary mocked harness was screenshotted in headless Chrome and deleted (it showed that SVG fills cannot read CSS variables and that bar animation needed `isAnimationActive={false}`; both fixed). **Migration 024 is not yet applied to the dev database**; until it is, the endpoint answers 503 waitingForSchema and polls skip storage. The interpretation of the arrays still needs comparing with the Onecta app through the raw view.
