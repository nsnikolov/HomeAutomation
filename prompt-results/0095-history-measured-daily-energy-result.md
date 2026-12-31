# History: измерените дневни kWh от eWeLink релетата

- **Дата и час:** 2026-12-31, 19:18–20:12 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit
- **Статус:** завършено. Без миграция. На NAS-а ще се вижда след deploy.

## Какво е направено

1. **Нов Basis `providerDaily`** (`Infrastructure/MySql/MeasuredDailyHistory.cs`), чете `device_energy_measured_days` (032):
   - денят е местният ден на имота, включително 23- и 25-часовите дни;
   - ден с ред е `measured` с покритие 1; ден без ред е `noData` (не 0);
   - днешният ден е `noData` с флаг `partialPeriod`, дори ако има ред;
   - Hour и Raw не измислят часове: отговорът е `dailyOnly: true`, без buckets и без точки.
2. **Логически устройства:**
   - ден изцяло в едно назначение взема стойността на това реле;
   - ден, в който релето е сменено, е `incomplete` с `deviceReplaced` и не влиза в сбора. При counter енергията денят се разделя в момента на смяната. Дневният сбор не може да се раздели по време, затова денят остава без стойност;
   - ден, който е само отчасти назначен, е `incomplete` с `unassigned`.
3. **Списъци:**
   - `history/series` добавя Energy (kWh) за устройство с поне един измерен ден и без собствена Energy серия: series id = − device id, source `ewelink-daily`, basis `providerDaily`;
   - логическите устройства показват метриката Energy за такива релета (`LogicalDeviceStore.LoadAsync`).
4. **Обобщение `daily`** в отговора: сбор на измерените дни, брой дни с измерване и брой дни без. Оценката от мощността никога не се добавя.
5. **Active power при Day:** всеки ден носи `dailyMeasured` до оценката. За физическа серия има и `daily` в отговора.
6. **Страница History** (на английски, като останалата страница):
   - Energy: плътни дневни колони, легенда „daily total measured by the relay“, бележка, че днешният ден е отворен и липсващите дни не са нула;
   - в обобщението „Measured energy“ с бележка „daily totals from the relay · N days measured, M days without“ (не „device counter“);
   - таблицата „by period“ показва „Measured X kWh“;
   - Hour/Raw: „The relay measures energy per day only. Choose the Daily resolution (Last 7 days or a longer range).“;
   - Active power по дни: секция „Measured and estimated energy“ с измереното (плътно) и оценката (щриховано) една до друга; за днес е само оценката. В обобщението има „Measured energy“ и отделно „Estimated energy“;
   - при месечен изглед (12 месеца) месецът сумира измерените дни и е „partial“, ако някой ден липсва.
7. **Документация:**
   - `docs/architecture/10-historical-telemetry.md` (Energy);
   - `docs/integrations/ewelink-cloud.md` (Daily energy-history archive → History);
   - handoff, индексът на промптовете и обобщението в промпта.

## Какво ще се вижда за Inverter In за декември

Това важи след deploy и при данните от NAS-а: 99 дни от 23.09 до 30.12.

- **Метрика Energy** (Inverter In → Energy):
  - с потребителски период от 01.12.2026 00:00 до сега (дневна резолюция) има 30 плътни колони за 1–30.12 и празен ден за 31.12;
  - обобщението е „Measured energy 718.35 kWh · daily totals from the relay · 30 days measured, 1 day without“;
  - с „Last 30 days“ (2–31.12) са 29 измерени дни и 1 без.
- **Last 12 months:** декември е един месец с „Measured 718.35 kWh (partial)“, защото 31.12 още е отворен. Септември има данни от 23.09 нататък.
- **Last 24 hours и Last 7 days** са по часове. За Energy те показват изречението, че релето мери само по дни. За 7 дни може да се избере Daily.
- **Active power по дни** (Last 30 days или потребителски период):
  - измереното (плътно, около 718 kWh за месеца) стои до щрихованата оценка (около 7.77 kWh при около 1% покритие);
  - двете стойности не се събират;
  - в обобщението са „Measured energy“ и отделно „Estimated energy … partial, from power readings“.

## Тестове

- Backend: Release build без предупреждения.
  - Windows без fixtures: 425 + 107 минали.
  - Linux (`dotnet/sdk:10.0` с временен `mysql:8.4` на порт 3307 и всички fixtures): 499 + 113 минали, 0 пропуснати.
- Нови backend тестове:
  - 5 в `MeasuredDailyHistoryTests`: измерен ден и ден без ред; днес; DST 25 h (25.10.2026) и 23 h (28.03.2027) с продължителност и стойност; смяна на релето в средата на деня, като дните преди и след нея вземат стойността на своето реле; частично и неназначено; сборът е само от измерените дни;
  - 1 MySQL тест в логическата fixture схема (`LogicalDeviceMySqlTests`): Energy липсва в сериите и метриките без измерени дни и се появява с тях; физическо четене по series id; Hour/Raw дават `dailyOnly`; логически Day buckets с ден на смяна; Active power по дни с `dailyMeasured` до оценката; реле без измерени дни е непроменено.
- Frontend: lint, type-check, Vitest 318 (5 нови: плътни колони и „Measured energy“, съобщението при Hour, мощност по дни с измерено и оценка, месечен сбор, редове на таблицата), build, Playwright 51/51.

## Променени файлове

- `src/backend/HomeAutomation.Application/TelemetryHistory.cs`, `LogicalDevices.cs`
- `src/backend/HomeAutomation.Infrastructure/MySql/MeasuredDailyHistory.cs` (нов), `TelemetryHistoryReader.cs`, `LogicalDeviceStore.cs`
- `src/frontend/home-automation-web/src/shared/types.ts`, `features/history/HistoryPage.tsx`, `HistoryCharts.tsx`, `historyModel.ts`, `HistoryPage.test.tsx`, `historyModel.test.ts`
- `tests/HomeAutomation.UnitTests/MeasuredDailyHistoryTests.cs` (нов), `LogicalDeviceMySqlTests.cs`
- `docs/architecture/10-historical-telemetry.md`, `docs/integrations/ewelink-cloud.md`, `docs/AI_HANDOFF.md`, `docs/prompts/0095-history-measured-daily-energy.md`, `docs/prompts/README.md`

## Ограничения (спазени)

- Към релетата не е изпратена нито една заявка. Архивът и worker-ът от 0094 не са пипани.
- Няма миграция и няма промени в Configuration Vault, OAuth или настройките.
- Няма deploy и няма push.

## Отворено

- Когато Energy се избере при „Last 24 hours“ или „Last 7 days“, страницата не превключва сама на дневна резолюция. Показва изречение, че трябва да се избере Daily.
- Сравнението на няколко устройства за Energy с `providerDaily` не е тествано отделно. Всяко устройство носи своите buckets, но смесено сравнение (counter с `providerDaily`) не е проверено.
- В отчета и на картата (`device_energy_days`) измереното вече се използваше от 0094. History е единственото ново място.

## Ръчно

- Deploy с `deploy/synology/deploy.ps1`. Не е нужна миграция: 032 е част от 0094.
