# Задача: Икони на стойностите в таблото (Dashboard)

Date: 2026-11-29

## Original prompt

Задача: Икони на стойностите в таблото (Dashboard)

КОНТЕКСТ
Плочките в таблото (групите „Къща“, „Двор“, „Инвертор“) показват само етикет и стойност. Искам всяка стойност да има малка стилизирана икона според типа си, за да се разпознава от пръв поглед. Това е малка, изолирана промяна: не пипай подредбата, групите, конфигурацията и данните.

Първо разгледай кода: компонента на плочката в таблото, откъде идва типът на измерването (measurement kind/unit/capability), какви иконки вече се ползват в приложението (например в sidebar-а) и дали има икон библиотека (lucide-react или друга). Следвай съществуващите конвенции. Без нови зависимости, освен ако няма никаква икон библиотека.

1. ИКОНА ПО ТИП (автоматично)
Направи един map/функция getTileIcon(measurement) → { icon, tone }, която избира иконата по типа на измерването и единицата, а НЕ по текста на етикета. Етикетите са на български и са по избор на потребителя.
- Температура (стайна/вътрешна): термометър, tone: temperature
- Външна температура: термометър с облак/слънце, tone: outdoor
- Температура на вода/термопомпа: термометър с капка или вълни, tone: water
- Целева температура на климатик: климатик + мишена (или термометър с мишена), tone: target
- Състояние вкл/изкл на отопление (например „Heating Emergency“): отоплител/радиатор или пламък, tone: heating. Иконата е активна при ON и сива при OFF.
- PV/соларна мощност: слънчев панел или слънце, tone: solar
- Активна мощност/товар/консумация: светкавица или щепсел, tone: power
- Внос от мрежата: електрически стълб/мрежа, tone: grid
- Вход/изход на инвертор (eWeLink): инвертор или стрелки вход/изход, tone: power
- Батерия %: батерия със запълване според процента, tone: battery
- Напрежение на батерия/мрежа (V): волтметър или светкавица в кръг, tone: voltage
- Влажност: капка, tone: humidity
- Ток (A): синусоида или „A“ в кръг, tone: power
- Непознат тип: неутрална икона (точка/графика), tone: neutral
Ако готовата библиотека няма подходяща икона (например климатик с мишена, отоплител, инвертор, батерия със запълване), направи малък inline SVG компонент в същия стил (stroke, еднаква дебелина на линията, viewBox 24×24). Не копирай чужди графики.

2. ВИЗИЯ
- Иконата е 18–20 px в кръгъл или заоблен квадратен „бадж“ около 32 px с лек фон в тона (например светлосиньо за grid, кехлибарено за solar, зелено за battery, оранжево/червено за heating, синьо-зелено за target, сиво за neutral).
- Цветовете за тоновете са в едно място (токени/константи) и ползват палитрата на приложението. Текстът и стойностите остават с контраст поне 4.5:1.
- Баджът стои вляво от етикета и стойността. Работи и в Compact, и в Detailed изгледа.
- Плочката не мени височината си заради иконата: без layout shift, еднакъв размер на всички плочки в реда.
- Иконите са aria-hidden. Етикетът остава текстов.
- Батерията показва запълването според %. Иконата на отоплението е приглушена при OFF.

3. ПО ИЗБОР: ПРОМЯНА НА ИКОНАТА
Ако в „Configure dashboard“ има лесно място за настройки на плочка, добави поле „Икона“: Автоматично (по подразбиране) или избор от същия списък икони. Пази го в конфигурацията на плочката, с обратна съвместимост (липсващо поле = автоматично). Ако това изисква сериозни промени в конфигурацията, НЕ го прави сега. Само го спомени в резюмето.

4. ТЕСТОВЕ И ПРОВЕРКА
- Unit тестове за getTileIcon: всеки тип от списъка + непознат тип, иконата за батерия при 0/35/100% и отоплението при ON/OFF.
- Пусни lint, type-check, тестовете и build-а и оправи грешките.

ОГРАНИЧЕНИЯ
- Не пипай управление на релета, температури или каквито и да е команди към устройства.
- Не променяй подредбата, групите, данните и live updates.
- Не прави commit/push. Накрая дай кратко резюме: променени файлове, таблица тип → икона и дали т. 3 е направена.

## Execution summary

Implemented 2026-11-29, frontend only, not committed (the prompt asked for no commit or push).

- `getTileIcon(measurement)` in [dashboardTileIcons.ts](../../src/frontend/home-automation-web/src/features/dashboardTileIcons.ts) picks `{ icon, tone }` from the source `metric`, falling back to the unit for metrics the build does not know (`°C`, `V`, `A`, `W`/`kW`, `Wh`/`kWh`, `Hz`), and never reads the label. On/off values (`heatingEmergency`, `heatingWarning`, `gridAvailable`, `switchOn`) return `active`; `batterySoc` returns a clamped 0–1 `level`. Only a reading the tile actually shows feeds these, so stale or invalid readings give a muted heater and an empty battery.
- [TileIcon.tsx](../../src/frontend/home-automation-web/src/features/TileIcon.tsx) renders an `aria-hidden` 32 px badge with an 18 px lucide icon (`Thermometer`, `ThermometerSun`, `Heater`, `SolarPanel`, `Zap`, `PlugZap`, `Gauge`, `UtilityPole`, `ArrowLeftRight`, `BatteryCharging`, `Droplet`, `Fan`, `SlidersHorizontal`, `TriangleAlert`, `CircleDot`) or an original inline SVG in lucide style (water thermometer, thermometer with target, battery with proportional fill, `V` and `A` in a circle, sine wave).
- Tone colours are CSS tokens on `:root` in [styles.css](../../src/frontend/home-automation-web/src/styles.css) (`--tone-<name>-bg/-fg`); every pair is at least 4.9:1, the muted OFF grey is 3.9:1. Text colours are unchanged.
- [DashboardWidgets.tsx](../../src/frontend/home-automation-web/src/features/DashboardWidgets.tsx) puts the badge to the left of a `.monitor-measure-body` wrapper that holds the unchanged label, value and detail. Values in one row now stretch to the row's height; the badge is shorter than the label and value lines, so it adds no height in Compact or Detailed.
- **Step 3 (icon override) not done.** Dashboard values are stored in normalized MySQL columns (`dashboard_values`: label, color_mode, custom_color), so an `icon` field needs a migration, the `DashboardValue` record, API validation and the store, not only the editor.
- **Verification:** `npm.cmd test` 200 passed (27 new in `dashboardTileIcons.test.tsx`: every listed type, unknown and unit fallback, battery at 0/35/100 % and clamping, heating ON/OFF/unknown, badge rendering in Compact and Detailed). `npm.cmd run build` (includes `tsc --noEmit`) passed; main chunk 441 kB. No lint script exists. Not checked in a real browser or against live data. Backend unchanged and not rerun.
