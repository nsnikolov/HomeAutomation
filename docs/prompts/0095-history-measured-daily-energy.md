# History: измерените дневни kWh от eWeLink релетата

Задача: страницата History да показва измерените дневни kWh от `device_energy_measured_days` (прибрани от релетата с hundredDaysKwh или импортирани от експорт, задача 0094) за eWeLink релетата, отделно от оценката от мощността.

КОНТЕКСТ
- На NAS-а архивът работи: Inverter In (device 679), Inverter out (680), Boiler (681), Cooker (683), по 99 дни 23.09–30.12.2026. Сумите съвпадат с приложението eWeLink.
- History днес за тези релета показва само Active power и „Estimated energy“ от интеграла на мощността. При 1% покритие това дава 7,77 kWh за декември, а измереното за Inverter In е 718,35 kWh.
- History вече има модел за измерена енергия (`HistoryEnergy`, Basis = counter; плътни колони, „Measured energy“ в обобщението, „never combined“ с оценката). Използвай го, вместо да правиш нов визуален модел.

КАКВО ДА СЕ НАПРАВИ
1. Backend (TelemetryHistory / TelemetryHistoryReader / HistoryEndpoints)
   - Нов източник на енергия за устройство с редове в `device_energy_measured_days`: Basis = `providerDaily` (дневен сбор, измерен от релето). Статус `measured` за ден с ред, `noData` за ден без ред (включително днешния незатворен ден).
   - Наличен само при резолюция Day (и в обобщението за избрания период). При Hour и Raw не измисляй часово разпределение: върни ясен статус/флаг, че измерването е само по дни, и UI да го покаже с едно изречение.
   - Ден = местният ден на имота (Europe/Sofia), както при останалите Day buckets, вкл. 23/25-часовите дни при смяна на времето.
   - Логически устройства: следвай съществуващите правила за assignment сегментите. Ден, който попада изцяло в едно назначение, взема стойността на това физическо устройство. Ден, в който назначението се сменя, се маркира като частичен и не се събира с цялата си стойност; провери как същото е решено за counter енергията и го повтори.
   - Списъкът със серии/метрики (`/history/series`) да показва Energy (kWh) за тези релета, когато има поне един измерен ден, с етикет, че е дневен сбор от релето.
   - Обобщение за периода: сбор на измерените дни, брой дни с измерване и брой дни без измерване в периода. Оценката от мощността остава отделна и никога не се добавя към измереното.
2. Frontend (features/history)
   - Метрика Energy за тези релета: плътни дневни колони (измерено), обобщение „Measured energy“ с бележка, че е дневен сбор от релето (не „device counter“).
   - При Active power с резолюция Day: енергийната секция показва измереното (плътно) и оценката (щриховано) една до друга, както е за counter + estimate; за днешния ден само оценка.
   - При Hour/Raw за Energy: кратко съобщение „Измерването от релето е само по дни – избери Day“.
   - Етикетите да следват езика на страницата; таблицата „by period“ да показва „Measured X kWh“ за дните с измерване.
3. Документация: docs/integrations/ewelink-cloud.md и docs/architecture/10-historical-telemetry.md – кратко за новия Basis.

ТЕСТОВЕ
- Backend: Day buckets от измерената таблица; ден без ред → noData; днешен ден → noData за измереното; Hour/Raw → статус „само по дни“; смяна на времето (23/25 часа); логическо устройство с две назначения и ден на смяна → частичен; сборът никога не включва оценка; сериите показват Energy само при наличие на измерени дни.
- MySQL интеграционен тест с fixture данни в `device_energy_measured_days`.
- Frontend (Vitest): плътни колони и „Measured energy“ за providerDaily; Active power Day показва измерено + оценка поотделно; съобщението при Hour; таблицата „by period“.

ОГРАНИЧЕНИЯ
- Без нови заявки към релетата и без промени в архива/worker-а от 0094.
- Без миграции (таблицата вече съществува). Без промени в Configuration Vault, OAuth или настройки.
- Не деплойвай на NAS-а. Без push.
- Запиши промпта и резултата по правилото от CLAUDE.md (prompt-results/0095-history-measured-daily-energy-result.md).
- Накрая: какво е добавено, какво ще види потребителят в History за Inverter In за декември, и колко време отне спрямо естимейта, който дадеш в началото.

Ако тестовете минат, направи commit.

## Изпълнение (2026-12-31, Claude Code)

Завършено, без миграция. Подробности и проверки: [резултат](../../prompt-results/0095-history-measured-daily-energy-result.md), [Historical telemetry → Energy](../architecture/10-historical-telemetry.md#energy), [eWeLink Cloud → Daily energy-history archive](../integrations/ewelink-cloud.md#daily-energy-history-archive).

- Нов Basis `providerDaily` (`MeasuredDailyHistory`): ден с ред → `measured`, без ред и днес → `noData`; Hour/Raw → `dailyOnly`; ден със смяна на устройството → `incomplete` + `deviceReplaced`; обобщение `daily` (сбор, дни с и без измерване).
- `history/series` показва Energy за устройство с измерени дни (series id = − device id); логическите устройства показват метриката Energy за такива релета.
- Active power при Day носи `dailyMeasured` до оценката; двете не се събират.
- History: плътни дневни колони, „Measured energy · daily totals from the relay“, съобщение за Hour/Raw, „Measured and estimated energy“ за мощността.
