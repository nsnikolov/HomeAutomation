# Резултат: HomeAutomation — Fix Notification Read Behavior

- **Промпт:** [docs/prompts/0067-notification-read-behavior.md](../docs/prompts/0067-notification-read-behavior.md)
- **Дата и час:** 2026-11-27 17:41 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `1b77d57` (2026-11-27 17:41) Mark a selected notification read and keep read state consistent
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

Clicking a notification in the bell now opens its incident and marks that one notification read. Opening the bell still reads nothing. The change is committed locally as `1b77d57` and not pushed; builds and tests pass.

**What was wrong:** the backend already did its part. It stores read state per user, accepts single IDs, never touches incidents, and tells all of that user's open tabs when something changes. The gaps were all in the frontend:
- Clicking a bell item navigated but never marked anything read.
- Failures were silent, nothing stopped repeated requests, and the counter only changed on the next refetch.
- **A timing bug:** if a read finished while the bell's first unread-count request was still loading, the count could stay at the old number. This could happen after a system notification opened the page, or when another tab's update arrived mid-load. Notification refreshes now cancel the older request first.

**How it works now:**
- **Selecting a notification:** in the bell or the notification history, it opens the incident and marks only that notification read.
- **Direct incident links:** a system notification click marks exactly that notification read, once. A plain link to an incident marks nothing, because one incident can have several notifications.
- **Counter and styling:** the counter and the item's appearance change only after the server confirms.
- **Failures:** they show a dismissible message, and the notification stays unread.
- **Duplicate requests:** an already-read notification sends nothing, and repeated clicks send one request.
- **Mark all read:** kept in both the bell and the history, with the same error handling.
- **Other tabs:** they update through the existing SignalR event.
- **Unread styling:** unread items have a coloured left border, a bold title and an "Unread" label, so the state doesn't rely on colour alone.
- **Keyboard and mobile:** bell rows are full-width links with focus outlines, at least 44 px tall (48 px on touch screens).
- **Independent states:** reading never acknowledges or resolves an incident, and acknowledging never marks anything read.

### Tests
| Run | Passed | Failed | Skipped |
|---|---|---|---|
| Backend with disposable test databases (two clean runs) | 357 | 0 | 11 |
| Backend without test databases | 309 | 0 | 59 |
| Frontend | 145 | 0 | 0 |

- **New tests:** 10 frontend tests and 1 backend database test, together covering every scenario you listed.
- **Frontend tests:** they use a fake per-user server and simulate two open tabs.
- **Backend test:** a read is stored for its reader only, and leaves the incident's status, acknowledgment, resolution and history unchanged.
- **Builds:** the backend built with zero warnings and the frontend build passed. The main frontend bundle grew from 522 kB to 524 kB; it was already over the size warning.
- **Not checked:** behaviour on a real phone or in a live browser session.

### Confirmations
- **Credentials:** vault credentials and OAuth behaviour were not modified.
- **Databases:** no real database records were modified. All database work used the throwaway local MySQL server, which is shut down again.
- **Destructive behaviour:** I found none to report.
- **Git:** nothing was pushed.
