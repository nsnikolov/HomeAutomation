# Резултат: Общи UI компоненти и формат на датите; DashboardTile и стабилна решетка на таблото

- **Промпт:** [docs/prompts/0082-shared-ui-and-dashboard-tiles.md](../docs/prompts/0082-shared-ui-and-dashboard-tiles.md)
- **Дата и час:** 2026-11-30 19:45 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** част 1 — този commit („UI: shared page header, freshness indicators, local date formatting“); част 2 — следващ commit
- **Статус:** частично (част 1 завършена, част 2 в процес)

## Част 1: общи компоненти и дати

- **Дати** (`src/shared/dates.ts`): `formatDateTime` дава „30.11.2026, 13:35“, `formatTime` дава „13:35“, а `formatWhen` показва само часа за днес. Има и `formatRelative` („преди 5 мин / 2 ч / 3 дни“), `formatDate`, `formatDayTime` за осите на графиките, както и календарни дати и месеци („30.11.2026“, „11.2026“).
  - Всичко е в часовата зона на имота, без UTC и без „GMT+2“.
  - `formatMoment` е премахнат, а всички места минават през helper-ите: Alerts, Automations, Devices, Logical devices, History, Energy, таблото, Growatt, Daikin (вкл. етикетите в диалога „Консумация“), eWeLink и Tuya.
  - History вече не показва UTC отместване. При часа, който се повтаря при смяната на часа, двата реда изглеждат еднакво („25.10.2026, 03:30“).
- **Полета за дата:** новият `src/shared/DateInput.tsx` е във формат дд.мм.гггг (с `withTime`: дд.мм.гггг чч:мм) във всеки браузър. Ползва се във филтрите на Alerts (инциденти и история на известията), в персонализирания период на History и във времената на logical devices.
- **Изнесени общи компоненти:**
  - `src/shared/PageHeader.tsx`: `PageHeader` (заглавие, описание, статус, обобщение, ред за синхронизация, превключвател и бутони), `SyncLine` и `PartialChip`. Ползва се на всички страници: Dashboard, Devices (списък и устройство), Energy, History, Alerts, Automations, Settings, Daikin, eWeLink, Tuya и Live Growatt (там вече има заглавие „Live Growatt“).
  - `src/shared/Freshness.tsx`: `StatusDot` и `FreshnessChip` (жълт чип „преди …“ с източника и пълния час в tooltip), плюс CSS правилото за приглушаване на остарели стойности.
  - `src/shared/ViewToggle.tsx`: `ViewToggle` (Компактно | Подробно или собствени опции, например Поток | Детайли), `useViewMode` и `useStoredChoice` (localStorage на страница).
  - `src/shared/Toast.tsx`: `useToast` и `Toast`. В eWeLink „Refresh succeeded.“ и грешките вече са toast, а не висящ ред.
  - Дублираните `StatusTone`/`statusLabels` в Daikin, `lastData`/`ago`, `StaleChip`, `SyncLine` и `CardViewToggle`/`useCardView` от `cards/CardParts` са заменени с общите.
- **Поправки:**
  - Имената на картите в eWeLink и Daikin не се пренасят посред думата. Дълго име се реже с „…“ и има tooltip с пълното име.
  - В eWeLink щитът „Иска потвърждение“ е малка значка в ъгъла на бутона за захранване, така че името има повече място.
  - Текстът „навън … / влажност …“ в Daikin е #46535f (около 7.6:1).
- **Проверка:**
  - Vitest: 248 passed. Новите тестове покриват helper-ите за дати (местно време, без UTC, смяна на часа, „преди …“), `StatusDot`, `FreshnessChip`, `PageHeader`/`SyncLine`, `ViewToggle`, `Toast`, `DateInput`, toast-а в eWeLink и имената на картите.
  - Обновени са очакванията за датите в Daikin, History, Tuya и logical devices.
  - Type-check и production build минаха. Предупреждението за главния chunk над 500 kB е отпреди. Няма lint script.
- **Ръчни команди:** няма.
