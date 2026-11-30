# Резултат: HomeAutomation — Milestone 7B: Logical Devices, Physical Device Replacement and Continuous History

- **Промпт:** [docs/prompts/0057-logical-devices-and-replacement.md](../docs/prompts/0057-logical-devices-and-replacement.md)
- **Дата и час:** 2026-11-26 01:08 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `35838fa` (2026-11-26 01:08) Add Milestone 7B logical devices and continuous replacement history
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Milestone 7B is implemented and committed locally as `35838fa` (not pushed). It is **not deployed**: I didn't apply migrations 017 or 018 to the live database, didn't run the backfill or initialization there, didn't restart the backend, and contacted no device or cloud. All builds and tests pass.

**How logical devices map to physical devices**
- A logical device has one or more channels, usually just `main`. Each channel is assigned to a physical device for a time interval `[from, to)`, so a reading at exactly the replacement time belongs only to the new device.
- I mapped at the device level rather than the endpoint level. Tuya puts temperature and humidity on separate endpoints, while eWeLink puts both on one, so device-level mapping lets a Tuya → eWeLink replacement just work.
- An endpoint is only pinned when one device reports the same measurement on several endpoints, such as a multi-gang relay.

**Replacement**
- Owner and Admin only. Each change is atomic: it closes the old assignment, opens the new one and writes an audit entry, or does nothing.
- Times are kept to the microsecond and never rounded. Backdating is allowed; future times are rejected.
- Compatibility uses canonical capability codes. No shared measurement means rejection; capabilities the new device lacks need explicit confirmation; a repeated measurement requires choosing an endpoint.
- Concurrent or stale requests get a 409 conflict rather than overwriting. In the test, four simultaneous replacements produced exactly one success and three conflicts.
- Changing a recorded replacement time is a separate, audited step that requires a reason. Archiving keeps all history readable.
- A replacement only changes database mappings. Credentials, polling, the vault and relays are untouched.

**Continuous history**
- Readings, raw or hourly or daily, come only from observations inside each assignment's interval. A reading from the new device before its start, or from the old device after its end, is never used, not even as a held value.
- So no energy-counter delta is ever calculated between two devices.
- For a 14:37 replacement, the 14:00 hour is split exactly. Stored hourly summaries are reused only away from the boundaries; the edges are recalculated from raw readings.
- Buckets are flagged `deviceReplaced`, `unassigned` or `notReported` where relevant. Measured and estimated energy stay separate fields, and unaggregated periods are never shown as zero.

**Dashboard**
- New `logical:{id}:{channel}:{Metric}` sources follow whichever device is currently assigned. They never show a reading taken before that device's assignment started.
- A measurement the current device can't report shows an unavailable explanation instead of a value.
- Existing widgets keep working unchanged. A new review step converts only the measurements you select, guarded by the layout revision.

**UI:** the Devices page has a Logical devices section showing the current and previous hardware, and a Replace device form. It shows capability differences, an exact time picker and a plain explanation that history is kept, and requires confirmation before saving.

**Initialization:** `--initialize-logical-devices --logical-property=N` is a dry run unless `--execute` is added. It creates one logical device per existing physical device, with assignments starting at 1970-01-01 so all recorded history stays with each device. It infers no past replacements, and rerunning it changes nothing.

**Migrations and permissions:** one new file, `database/migrations/018_logical_devices.sql`. It only creates tables; 014–017 are unchanged. No permission changes are needed.

**Deployment** (in the README, only with your approval):
1. Back up the database with `mysqldump`.
2. `--migrate` with the migration account (applies 017 and 018).
3. Restart the backend at a planned window.
4. Run the 7A backfill as a dry run, then with `--execute`.
5. Run the initialization as a dry run, then with `--execute`.
6. Check the Devices page and existing dashboard widgets.
7. Try a safe replacement using a spare sensor already in the system.

**Verification**
- **Backend:** the Release build passed with 0 warnings. 265 tests passed and 11 were skipped (other opt-in database suites), on two consecutive runs. The 7A, logical-device and dashboard database tests ran in parallel against a throwaway MySQL 8.0.46 instance using restricted runtime accounts. I've since shut that instance down.
- **Frontend:** the production build and all 57 Vitest tests passed.
- **CLI:** an initialization dry run against the throwaway database wrote nothing.

**One fix to 7A code:** the parallel test run showed that the rollup lock was shared across every database on the same MySQL server, so a rollup in one schema could silently skip another. I scoped the lock name to the current database.

**Still to decide or do**
- **Growatt inverter replacement** isn't supported. The existing identity check rejects a new inverter serial until the Growatt configuration is changed in a separate workflow. I deliberately didn't weaken that check, and it is documented.
- **Creating logical devices and correcting times** are available through the API only; the UI covers replacement.
- **Devices added after initialization** need the command rerun, or creation through the API.

The full design is in `docs/architecture/11-logical-devices.md`, with an addendum to ADR 0007. The README, data model, 7A document, handoff and prompt 0057 are updated.
