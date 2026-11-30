# Резултат: HomeAutomation — Advanced Event Rules, Composite Conditions, Severity and Notification Architecture

- **Промпт:** [docs/prompts/0065-event-rules-incidents-notifications.md](../docs/prompts/0065-event-rules-incidents-notifications.md)
- **Дата и час:** 2026-11-27 14:24 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `a2bf0b4` (2026-11-27 14:24) Add event rules, correlated incidents and notifications
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

The event-rules, incidents and notifications subsystem is built, tested and committed locally as `a2bf0b4`. Nothing was pushed or deployed: migration 021 hasn't been applied to any real database, and no rules exist anywhere.

**The earlier notification spec:** as you chose, I used this prompt's Phase 15 list as its requirements. Prompt 0065 records that the original text wasn't available.

### 1. Architecture
There are four separate layers:
- **Signals:** the latest readings, device connectivity, and offline and fault events.
- **Rules:** validated definitions with a revision history.
- **Incidents:** one per property and correlation group, with a timeline.
- **Notifications:** a record per message and per member, plus a separate delivery record per channel.

Alerts never control equipment; nothing in this code path can reach a provider. ADR 0008 records the decision.

### 2. Rule engine
- **Timing:** evaluation starts about a second after each telemetry write for a property, and a full pass runs every 30 seconds. It runs in the background whether or not a browser is open.
- **Concurrency:** each property is evaluated in one transaction behind a lock, so several workers can't create duplicate incidents. The database also enforces at most one active incident per group.
- **Restarts:** each rule's detection state is stored, so an ongoing outage keeps its incident after a restart.

### 3. Conditions and operators
- **Operators:** below, at or below, above, at or above, equals, does not equal, on/off, event occurred, and state changed.
- **Only valid choices:** numeric comparisons are never offered for on/off or state signals.
- **Inputs:** device measurements, installation measurements, connectivity, and offline or fault events.
- **Multiple signals:** a condition can check several devices with "every" or "any", for example both inverters.
- **Limits:** groups nest up to three levels deep, with up to 12 conditions.
- **Thresholds:** units must match the signal, and each threshold can have a recovery value to prevent flapping.

### 4. Composite rules and missing data
Each condition is True, False or Unknown. A reading older than its allowed age, or a device that moved away, is Unknown, never zero or false. Unknown cancels a pending activation but never resolves an incident. So 0 V now combined with a battery reading from yesterday does not open the Critical rule.

### 5. Correlation and escalation
Rules in the same correlation group share one incident, whose severity is the highest active rule's. Escalating clears any acknowledgment, so a new Critical needs attention again.

A database test replays your Countryside House scenario. It opens one Warning incident, escalates the same incident to Critical at 49%, and stays Critical at 52%. It drops back to Warning at 58% after the confirmation period, then resolves at 228 V with the outage duration and an Info recovery notification.

A battery rule without a group is its own incident. Nothing is suppressed unless a rule explicitly says so.

### 6. Migration 021
It adds 11 tables and changes no existing ones. It needs no new database permission, because deleting a rule only hides it. The API's readiness check does not depend on it. I applied it with a migration account limited to `CREATE, ALTER, REFERENCES, SELECT, INSERT, UPDATE` on a throwaway database.

### 7. Event sources
- **Devices:** measurements from Growatt, Daikin, eWeLink and Tuya, connectivity, and offline or fault events.
- **Not yet supported as rule inputs:** logical devices (which follow a replaced device) and provider sign-in status.

### 8. Browser notifications
- **When they appear:** a system notification appears only when the tab is in the background and permission is granted.
- **Outcome tracking:** the page reports whether it was shown, and the history shows the result.
- **Sound:** a Critical sound is optional.
- **Critical visibility:** active Critical incidents stay in a banner until they resolve, even if all notifications were read.
- **Preferences:** each user can choose by severity and event type. In-app Critical notifications cannot be turned off.

### 9. Screens
- **Automations → Alert rules:**
  - **Rule list:** filters by property, severity and status.
  - **Rule management:** enable, duplicate, and delete with confirmation.
  - **Editor:** a visual editor that shows a plain-language summary.
  - **Preview:** checks the rule against current readings without creating anything.
  - **Templates:** offered only when matching signals exist, and they open disabled for review.
  - **Grid outage setup:** a confirmed one-step setup for the two grid outage rules.
- **Alerts page:**
  - **Incidents:** each incident's timeline shows the values and when they were observed, and Owners, Admins and Operators can acknowledge.
  - **History:** a searchable notification history.
  - **Settings:** your notification settings.
- **Header:** a notification bell.

### 10. Mobile push
Push would be a new delivery channel, plus a store of registered phones. Delivery records, retries, expiry and outcome reporting are already channel-neutral, and a test proves a fake push channel works.

### 11. Tests
| Run | Passed | Failed | Skipped |
|---|---|---|---|
| Backend with disposable test databases (two clean runs in a row) | 353 | 0 | 11 |
| Backend without test databases | 307 | 0 | 57 |
| Frontend | 123 | 0 | 0 |

- **New tests:** 22 backend and 10 frontend.
- **Database account:** the alert database tests ran with an account limited to `SELECT, INSERT, UPDATE`.
- **Builds:** the backend built with zero warnings. The frontend build passed.
- **Not covered by a dedicated test:** rate limiting of repeated escalation notifications is implemented, but no test exercises it.

### 12. Performance and reliability
- **What it reads:** only the referenced signals' latest values, with capped look-backs, never full history.
- **What it writes:** properties with no rules write nothing.
- **Duplicate telemetry:** duplicate and late samples cannot reopen or re-notify.

### 13. Deploying
1. Back up the database.
2. Run `--migrate` with the migration account.
3. Restart the API.

Optional settings are `Alerts:SweepSeconds`, `MinimumRenotifySeconds` and `DeliveryExpirySeconds`. Nothing alerts until someone creates rules or confirms the grid outage setup.

### 14. Limitations
- **Logical devices:** rules can't reference them yet, so a rule must be edited after its device is replaced or moved.
- **Inputs and channels:** provider sign-in status isn't a rule input, and there is no push or email channel yet.
- **Browser notifications:** they reach only open sessions.
- **Not checked on real devices:** live behaviour with real Growatt timing and real browsers is untested.
- **Bundle size:** the main frontend bundle grew from 510.5 kB to 522 kB for the bell and banner. It was already over the size warning before this change.
- **Knowledge graph:** not updated, because graphify isn't installed here.

### 15. Commit
`a2bf0b4`. The pre-existing untracked files were left out.

**Confirmations:**
- **Credentials:** existing vault credentials and OAuth behaviour were not modified.
- **Databases:** no real database records were modified. All database work used a throwaway local MySQL server, now shut down. The migration check ran in Production mode with no launch profile, so stored developer credentials were never loaded.
- **Git:** nothing was pushed.
