# Резултат: HomeAutomation — Milestone 7D: Continuous eWeLink Power Telemetry

- **Промпт:** [docs/prompts/0059-continuous-ewelink-power-telemetry.md](../docs/prompts/0059-continuous-ewelink-power-telemetry.md)
- **Дата и час:** 2026-11-26 13:52 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `73bc40a` (2026-11-26 13:52) Add Milestone 7D background eWeLink electrical collection
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Milestone 7D is committed locally as `73bc40a` (not pushed). The backend can now collect eWeLink power, voltage and current history with no browser open. Collection is off by default and has only been checked against mocked devices, not your real meters.

**Why history needed an open page**
- The meters (UIID 5 and 32, including your PSF-X67s) only send power, voltage and current during a 60-second reporting window. Inside that window they report only when power changes by more than 2 W, voltage by more than 5 V, or current by more than 0.03 A.
- The backend opened those windows (the `uiActive` command) only while an operator had the eWeLink page open.
- The five-minute HTTP poll does return power values, but they are the cloud's last-held copies with no measurement time. They correctly stay out of history.
- I also found and fixed a related bug. When power changed but voltage didn't, the unchanged voltage in that genuinely new report was thrown away.

**How collection works now**
- **Schedule:** with `Ewelink:ContinuousElectricalCollection=true`, the existing WebSocket worker opens one 60-second window per eligible meter every `Ewelink:ElectricalCollectionSeconds` (default 900 s, allowed 300–3,600 s). There is no new worker and no migration.
- **What it sends:** only `{"uiActive":60}`. No relay or energy-counter commands, and nothing to devices that aren't owned, assigned and online.
- **Many users:** open tabs or users share one window per device, so provider traffic doesn't grow with browsers.
- **Restarts:** windows are spread over the first few minutes after a restart, and collection resumes on its own.
- **Request budget:** the interval stretches automatically to stay within CoolKit's free quota. Electrical windows also pause for the rest of the UTC day once that day reaches 1,406 requests. That cap applies to the existing live view too, which previously could spend the monthly quota in hours.
- **Failures:** a device that doesn't respond backs off on its own without stopping the others. Lost acknowledgements reconnect the socket after three in a row.
- **Diagnostics:** a mode line at startup and a summary every 15 minutes, with counts and ages only, never device IDs or values.
- **Settings storage:** two optional fields in the stored provider settings. Profiles imported before this change still load, with collection off.

**What to expect in History**
- Every stored sample is a real device report, timed by when the server received it. A timer never writes a value, and cached HTTP values are never stored.
- The 2-minute hold per reading is unchanged. One report every 15 minutes therefore covers at most about 13% of an hour, so estimated energy will show as partial (below the 80% threshold), with gaps where readings are missing.
- Charts and logical-device history pick up the new samples with no changes.

**Request budget at the default 5-minute poll** (HTTP uses about 864 requests a day)

| Meters | Effective interval with the 900 s default | Window requests per day |
|---|---|---|
| 5 | 900 s | 480 |
| 10 | about 27 min | 542 |
| 20 | about 53 min | 542 |
| 50 | about 2.2 h | 542 |

A 5-minute window per meter fits the free quota for only one or two meters.

**Tests**
- **Backend:** the Release build had no warnings. With the throwaway MySQL 8.0.46 test databases, 287 tests passed and 11 were skipped (opt-in suites without their databases set up), on two runs in a row. Without those databases, 272 passed and 26 were skipped.
- **New tests:** 21 unit tests, plus one end-to-end test that confirmed collection with no viewer, the budget charge, stored samples, the honest coverage, and the daily cap.
- **Frontend:** the production build passed and all 83 Vitest tests passed.

The live database, running backend, providers and devices were not touched.

**Not yet known; needs your real meters**
- Whether a meter reports as soon as a window opens. If it doesn't, a steady load may record nothing.
- Whether CoolKit counts WebSocket messages against its request quota. I count them, conservatively.
- Whether UIID 5/32 models other than the PSF-X67 accept the reporting command.

**To deploy and check it (only with your approval)**
1. Back up the database. No new migration is needed.
2. Set `Ewelink:ContinuousElectricalCollection=true`. Because your eWeLink settings come from the encrypted settings store, the value must be set in the regular configuration and then re-imported, dry run first.
3. Restart the backend at a planned time and close all browser tabs.
4. Leave it 24 hours, then check the collection summaries in the API log and the two read-only SQL queries in the [integration guide](docs/integrations/ewelink-cloud.md#background-electrical-collection-milestone-7d).
5. To roll back, set the flag to `false` and restart. Samples already collected stay in history.

The full design is in [13-ewelink-electrical-collection.md](docs/architecture/13-ewelink-electrical-collection.md). I also updated the integration guide, docs 10 and 12, the README, the handoff, and archived the prompt as 0059. Graphify isn't installed in this checkout, so I didn't refresh the knowledge graph. I've stopped here and haven't started Milestone 7E.
