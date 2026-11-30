# Резултат: HomeAutomation — Property, Room and Device Management, Safe Account Actions and UX Improvements

- **Промпт:** [docs/prompts/0063-property-room-device-management.md](../docs/prompts/0063-property-room-device-management.md)
- **Дата и час:** 2026-11-27 09:03 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `6fc3dcc` (2026-11-27 09:03) Add property, room and device management with safe account actions
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Property, room and device management is built, tested and committed locally as `6fc3dcc`. Nothing was pushed, and nothing has been deployed: migration 020 hasn't been applied to any real database, and an upgraded backend reports not ready until it is.

### 1. Where the default rooms come from
Only migration 002 creates them. It seeds Countryside House with three rooms (plant, living, utility), a `solar` installation and a `simulator` connection. The migration ledger stops it from running again, so this is old seed data, not something re-created at startup. Growatt sync also creates its installation, but only for the property its site key points to. New properties now start with no rooms, devices, installations, simulator data or provider profiles.

### 2–3. Data model and migration
- **Migration 020** adds:
  - a property description and a request id that makes creation safe to retry;
  - a "deleted" timestamp, so deleting a property hides it instead of erasing it;
  - a room description;
  - a custom device name;
  - a "retired" timestamp for the old device record after a move;
  - a new `management_audit` table.
- **ADR 0007** has a new addendum explaining why history isn't re-keyed when a device moves.

### 4. Properties
- **Who can do what:** only the installation administrator can create a property. Owners and Admins can edit one; only an Owner can delete one.
- **Delete:** shows what the property contains first and requires typing the exact property name. Only devices currently in the property block deletion.
- **What deletion keeps:** rooms, history, dashboards and encrypted provider settings stay in the database. The property disappears for every member.
- **If you're viewing it:** the page returns to your property list.

### 5. Rooms
- **Optional:** a new property shows "No rooms yet. Add your first room."
- **Deleting a room** clears its assignments and keeps the devices.
- **One-time clearing:** `--clear-room-assignments` removes every room assignment. It's a dry run unless both confirmation flags are given, runs in one transaction, and is safe to repeat.

### 6. Moving devices between properties
- **Which devices:** Daikin, eWeLink and Tuya devices can move between properties where you're Owner or Admin in both.
- **History:** the old device record is kept, with its history, in the original property. The destination gets a new record, or reactivates its old one if the device was there before. No telemetry is rewritten.
- **What resets:** logical device assignments in the old property end at the moment of the move. The room is cleared, and eWeLink relay controls must be re-enabled deliberately.
- **Refused:** Growatt devices, and any device with a Daikin or eWeLink command still awaiting readback.
- **Concurrency:** if two people move the same device at once, exactly one move succeeds.

### 7. Names and audit
Custom names survive provider sync and moves, and clearing one restores the provider's name. Each device page now shows its history of assignments, room changes, renames and moves. Who made each change is recorded but not displayed.

### 8. Daikin account actions
- **Refresh discovery** stays visible on the page.
- **Reconnect** moved into the account menu. It asks for confirmation, then starts the same OAuth flow as before.
- **Disconnect** moved into the account menu and requires typing `DISCONNECT`.
- **Disconnect behaves exactly as before:** it only clears the stored ONECTA tokens. As required, I reported this as existing destructive behavior and didn't change it.

### 9. Interface
- **Provider pages:** "Assign here" stays for unassigned devices. Devices already in the property now get "Save room" instead.
- **Devices page:** each device has a three-dot menu (Rename, Change room, Move to another property). A new "Devices in your other properties" section offers "Move to this property".
- **Shared components:** a reusable confirmation dialog (typed confirmation, blocked state, one submission at a time) and a three-dot menu.
- **No reload needed:** everything refreshes after each action.

### 10. Authorization
- **Enforced in the backend:** non-members get 404 and members without the role get 403. Every change requires the anti-forgery token.
- **Deletion and assignment can't race:** they're serialized on the property, so an assignment can't land in a property that was just deleted.
- **Missing grant:** without the new database permission, room deletion returns a clear 503 and changes nothing.

### 11. Test results
| Run | Passed | Failed | Skipped |
|---|---|---|---|
| Backend with disposable MySQL test databases (two clean runs in a row) | 331 | 0 | 11 |
| Backend without test databases | 295 | 0 | 47 |
| Frontend (Vitest) | 109 | 0 | 0 |

- **Backend build:** Release, zero warnings.
- **Intermittent failure:** one earlier backend run failed once in an existing 7D eWeLink timing test (`LostAcknowledgementsBackOffPerMeterThenReconnectTheSocket`). It passed alone and in every later run; it isn't related to this change.
- **Command test:** I ran `--clear-room-assignments` against a disposable test database. The dry run wrote nothing, `--execute` alone was refused, the confirmed run cleared and audited the assignments, the rerun found nothing, and all rooms remained.
- **Frontend bundle:** the size warning for the main bundle already existed before this change (503.6 kB). Lazy-loading the Settings page brought it to 513 kB.

### 12. Manual steps when you deploy
1. Back up the database.
2. Apply migrations 017–020 with the migration account (`--migrate`).
3. Run `GRANT DELETE ON <schema>.rooms TO <runtime account>;`
4. Restart the backend.
5. Optionally, if you want existing room assignments cleared: run `--clear-room-assignments` as a dry run first, then add `--execute --confirm-room-assignment-clearing`.

### 13. Limitations and follow-up
- **Restoring a deleted property:** only possible directly in the database; there's no UI for it.
- **Growatt:** moving hardware still requires changing the site configuration.
- **Logical devices:** they stay in the original property after a move.
- **Audit:** shows the latest 100 events per device.
- **Knowledge graph:** not updated because `graphify` isn't installed here.
- **Left out of the commit:** untracked files that were already there before this task (`.codex/`, `.vscode/*`, the PowerShell scripts, logs, `graphify-out/`).

### 14. Commit
`6fc3dcc`. This commit also updates the README, the setup SQL example, the architecture docs (including the new `16-property-room-device-management.md`), the handoff, and prompt 0063 with its index entry.

**Confirmations:**
- **Credentials:** existing vault credentials were not modified.
- **Databases:** no development or production database records were modified. All database tests ran only on a disposable local MySQL server, which is now shut down.
- **OAuth:** the existing flows are unchanged; only confirmation steps were added.
- **Git:** nothing was pushed to the remote.
