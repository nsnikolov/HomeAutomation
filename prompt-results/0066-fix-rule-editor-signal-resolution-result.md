# Резултат: HomeAutomation — Fix Rule Editor Signal Resolution and Duplicate Signal Labels

- **Промпт:** [docs/prompts/0066-fix-rule-editor-signal-resolution.md](../docs/prompts/0066-fix-rule-editor-signal-resolution.md)
- **Дата и час:** 2026-11-27 17:03 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit-и:** `b3f9a53` (2026-11-27 17:03) Fix alert rule editor signal resolution and equal device labels
- **Статус:** завършено
- Възстановено от историята на сесиите на 2026-11-30.

## Резюме

I've fixed all three issues and committed the change locally as `b3f9a53`. Nothing was pushed, and builds and tests pass.

### Root cause: valid signals showed as unavailable, and the grid setup said "an unavailable signal"
The server and the browser wrote signal IDs in two different formats.
- **Server:** the signal list it sends to the editor wrote the metric name the C# way, for example `m:d21:main:BatterySoc`.
- **Browser:** the editor built the ID from the saved signal, where the metric arrives as `batterySoc`.

So every measurement lookup failed, and the editor fell back to "no longer available" with no threshold box. The grid setup dialog failed the same way. "Went offline", "reported a fault" and connectivity signals have no metric in their ID, so they matched, which is why only measurements broke.

The preview never used these IDs; it evaluates the saved signal directly, which is why it read 38% correctly. Templates were always correct too. The earlier frontend tests built their test IDs in the browser's spelling, which hid the mismatch.

### Root cause: duplicate labels
They are genuinely different signals: two devices both named "Heatpump", with different device IDs. The label only showed that name. No entries are duplicated.

### What changed
- **One signal ID:** the server and browser now produce the same ID, defined once on the server. The editor, rule list, templates, grid setup and preview all look signals up the same way. IDs aren't stored anywhere, and saved rules are unchanged, so no migration is needed.
- **Telling equal names apart:** devices that share a name keep it and get the first detail that differs: model, then manufacturer, then room, then device number. With your devices that should read "Heatpump (Altherma)" and "Heatpump (PSF-X67)" if their models differ. The same names appear in the editor, preview, incident timelines and notifications.
- **Missing vs. no reading:** a saved signal the property no longer offers stays as it is. The editor marks it unavailable, explains why and keeps its threshold editable; it never swaps in another signal. A signal that exists but has no recent reading is shown differently, with its latest value or "No reading yet".
- **Grid outage dialog:** it now shows device names, comparisons and thresholds. The confirm button stays disabled until the names have loaded.
- **Switching property** on the rules page closes any open draft or dialog.

### Tests
| Run | Passed | Failed | Skipped |
|---|---|---|---|
| Backend with disposable test databases (two clean runs) | 356 | 0 | 11 |
| Backend without test databases | 309 | 0 | 58 |
| Frontend | 135 | 0 | 0 |

- **New tests:** 3 backend and 12 frontend, one for each of the 12 scenarios you listed.
- **Builds:** the backend built with zero warnings, and the frontend build passed.
- **Not run:** I didn't check it in the real app against your development data, so the exact "Heatpump" suffixes there are unconfirmed. The knowledge graph wasn't updated because graphify isn't installed here.

### Confirmations
- **Credentials:** vault credentials and OAuth behaviour were not modified.
- **Databases:** no real database records were modified. All database work used the throwaway local MySQL server, which is shut down again.
- **Rules:** no rule was created or enabled outside that throwaway database.
- **Destructive behaviour:** I found none to report.
- **Git:** nothing was pushed.
