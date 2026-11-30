# Резултат: HomeAutomation — Milestone 7A: Historical Telemetry, Aggregation and History APIs

- **Промпт:** [docs/prompts/0056-historical-telemetry-aggregation.md](../docs/prompts/0056-historical-telemetry-aggregation.md)
- **Дата и час:** 2026-11-26 00:08 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `754615e` (2026-11-26 00:08) Add Milestone 7A historical telemetry aggregation and history API
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Milestone 7A is implemented and committed locally as `754615e` (not pushed). It is **not deployed**: I didn't apply migration 017 to the live database, didn't restart the backend, and didn't contact any provider or device. Polling, ingestion, the dashboard and the existing history endpoints are unchanged.

**What it does**
- **Hourly history:** migration 017 adds hourly summaries (UTC hours) for each existing telemetry series, plus a record of which time range has been aggregated. Anything outside that range is reported as "not aggregated" rather than as empty or zero. Raw observations are only read, never changed or deleted.
- **Background worker:** every 15 minutes it recalculates the last 72 hours, so late readings are picked up, and catches up after downtime. It uses a database lock so it never overlaps the backfill. It only writes hours whose values changed, and it waits quietly until 017 is applied.
- **Daily history:** days follow `properties.time_zone`, including 23- and 25-hour DST days and zones like +05:30 and +05:45. Full hours come from the stored summaries. When local midnight falls mid-hour, those partial hours are calculated from raw samples. Tests confirm this gives exactly the same result as a direct calculation over the whole day.
- **New API routes** (inside the existing property-membership check):
  - `history/series` lists a property's series.
  - `history` returns raw, hourly or daily data with coverage, quality and energy provenance, and has range and size limits.
  - Where a Tuya sensor has two streams, the `tuya-sensor-report` stream is preferred; the other is listed as an alternative, never merged.
- **Backfill command:** `--backfill-telemetry-rollups` is a dry run unless `--execute` is given. It works in 7-day chunks, newest first. If interrupted, rerunning the same command continues where it stopped, and repeated runs write no duplicates.

**Coverage and gaps.** Each reading counts as valid until the next one, but no longer than that provider's existing freshness window (Growatt 15 min, Daikin 35, eWeLink 7 or 2 for electrical, Tuya 65, simulator 45 s). Anything beyond that stays uncovered and is never filled with zero. A bucket below 80 % coverage is marked `incomplete`.

**Energy.** Measured and estimated energy are separate fields and are never added together.
- **Estimated:** integrated from power readings (W). Battery power is split into charge and discharge.
- **Measured:** from the Growatt daily counters, which restart at midnight in the Growatt time zone, and the simulator counter. Counter resets, implausible jumps and long gaps are flagged.
- **Growatt:** per-inverter counters stay per inverter. Site totals come only from the installation-level series the mapper already writes, so nothing is double-counted. There is no property-wide energy total.

**Database changes**
- New file: `database/migrations/017_telemetry_rollups.sql`. It only creates two tables.
- No permission changes. The tests ran rollups and reads as an account limited to `SELECT, INSERT, UPDATE`.

**Commands** (run from the repository root, only with your approval):
```powershell
dotnet run --project src/backend/HomeAutomation.Api -- --migrate      # migration account
dotnet run --project src/backend/HomeAutomation.Api -- --backfill-telemetry-rollups --history-property=1           # dry run
dotnet run --project src/backend/HomeAutomation.Api -- --backfill-telemetry-rollups --history-property=1 --execute
```
Optional backfill filters: `--history-series=…`, `--history-from=…`, `--history-to=…`.

**Verification**
- The Release build passed with 0 warnings. 236 tests passed; the 12 skips are other opt-in database suites.
- The new history database tests ran against a throwaway MySQL 8.0.46 instance I started on port 3417. They covered upgrading a populated 016 database with earlier migration checksums unchanged, first-write-wins, late data, a failed transaction, and an interrupted then resumed backfill.
- A dry run of the backfill command against that throwaway database wrote nothing. I shut the instance down afterwards; your MySQL80 service was not touched.
- The frontend was unchanged and not rebuilt. `graphify update` wasn't run because graphify isn't installed.

**Limitations**
- eWeLink temperature and power history comes only from WebSocket messages. Power readings arrive only while someone has the live view open, so eWeLink energy estimates will usually show low coverage.
- Tuya relay readings keep their last status time, so long ON periods show as incomplete rather than assumed ON.
- Readings that arrive more than 72 hours late need a manual backfill rerun.
- Retention, a stored daily table and partitioning are deferred until real storage growth is measured. Estimates are in the new document.

One change to existing code: Tuya's stream-name constant went from `private` to `internal`. I also renamed a column during development because `last_value` is a reserved word in MySQL 8; that version of 017 never applied anywhere.

Full details are in `docs/architecture/10-historical-telemetry.md`. The README, data model, ADR 0006, handoff and prompt 0056 are updated.
