# Daikin local LAN source (read-only)

The `daikin-local` adapter reads two Daikin air conditioners directly over the property LAN, through the classic HTTP API of their Wi-Fi adapters. It is an **additional, read-only source**: ONECTA stays the main source, and the only one for discovery, commands, command confirmation and the request budget. When the local network cannot be reached, the cards, dashboard, alerts and automations go on using ONECTA. This is the normal state while the backend has no VPN to the property.

Prompt: [0086](../prompts/0086-daikin-local-lan-with-cloud-fallback.md). Probe scripts: [tools/lan-probe/](../../tools/lan-probe/). The probe results (`*.txt`) are kept out of Git because they contain device identifiers.

## Probe results (Sturgel, 2026-12-05, 192.168.0.0/24)

| Unit | Address | Module | Local API |
| --- | --- | --- | --- |
| Sturgel Kitchen | 192.168.0.110 | `type=aircon`, firmware `4_2_303` | **Yes.** UDP discovery on port 30050 and unauthenticated HTTP GETs. |
| Sturgel Room 1 | 192.168.0.121 | `type=aircon`, firmware `4_2_303` | **Yes**, as for Kitchen. |
| Sturgel Big Room | 192.168.0.113 | `type=GPF`, `protocol=DGC` | **No.** Every API path returns 404. Cloud only. |
| Sturgel Small room 2 | 192.168.0.122 | `type=GPF`, `protocol=DGC` | **No**, as for Big Room. Cloud only. |
| Altherma | 192.168.0.107 | BRP069A78 | **No.** The `/mca` WebSocket returns 404. Cloud only. |

The answers carry no timestamp of their own. The observation time is therefore the moment the backend received the answer, recorded with `timestamp_source = serverReceived`.

## Requests

The client sends only a GET to these paths:

- `/common/basic_info`, to check the unit's name;
- `/aircon/get_control_info`;
- `/aircon/get_sensor_info`.

`/aircon/get_week_power` (`today_runtime`) is allowed but not polled yet. No `set_*` path exists in the client: it has no method or path parameter and sends no request body. A unit test checks this.

**Request limits:**

- **Addresses:** only explicitly configured dotted IPv4 addresses inside 10.0.0.0/8, 172.16.0.0/12 or 192.168.0.0/16. Host names, ports, other spellings of an address, and public or loopback addresses are refused.
- **Redirects** are refused.
- **Timeout:** 3 seconds per request.
- **Answer size:** at most 8 KB.
- **No proxy or cookies.**
- **Answers:** must start with `ret=OK`; a repeated key rejects the whole answer, and malformed pairs are dropped.

## Field mapping

| Local field | Metric / view field | Notes |
| --- | --- | --- |
| `pow` 0/1 | `SwitchOn` | |
| `mode` | `OperatingMode` | 0, 1 and 7 → `auto`; 2 → `dry`; 3 → `cooling`; 4 → `heating`; 6 → `fanOnly`. These are the ONECTA spellings. Other values are missing. |
| `stemp` | `TargetTemperature` | A number from 10 to 32 °C. `M` and `--` (dry or fan mode) are missing. |
| `htemp` | `Temperature` | Room temperature. `-` is missing. |
| `otemp` | `OutdoorTemperature` | `-` is missing. |
| `hhum` | `Humidity` | Only when it is a number from 0 to 100. `-` is missing. |
| `f_rate` | `FanSpeed` and the card's fan mode | `A` → auto, `B` → quiet (fan mode only, no speed, as ONECTA reports them); `3`–`7` → fixed speed 1–5 (ONECTA's fixed scale). This is a clean correspondence, so no raw status is stored. |
| `err` | the card's fault (`LAN-<code>`) | Only when non-zero and fresh. It is **not** written as telemetry or device state, so it never competes with ONECTA's fault record. |
| `cmpfreq` | — | Parsed, not stored. `999` means not supported. |

A missing value is never stored as 0. All samples go to the **same internal device and `climate` endpoint** that ONECTA writes, under source `daikin-local`. ONECTA keeps writing source `daikin` unchanged.

## Configuration

These are ordinary settings, not secrets, and the adapter is **off by default**. Since [prompt 0088](../prompts/0088-vault-grant-keys-and-daikin-local-settings.md) they live in the database as a per-property profile (provider `daikin-local` in `configuration_profiles`, no credentials). The installation configuration is only the starting point and the emergency switch.

| Setting | Range | Meaning |
| --- | --- | --- |
| Enabled | on / off | Reads the listed units. An enabled profile needs at least one unit. |
| Interval | 15–900 s (default 60) | Between polls of each unit. |
| Units | at most 16 | Each one is a current Daikin air conditioner of **this** property (chosen from its devices) and an RFC 1918 IPv4 literal such as `192.168.0.110`. A unit and an address appear once. |

**Settings.** Settings → **Daikin локално (LAN)** is for Owner and Admin of the property, over HTTPS (Viewer and Operator see it read-only). It shows each unit's last local state.
- **Saving.** A save is revision-checked, audited per setting (`configuration_audit`, provider `daikin-local`) and applies **without a restart**: the worker re-reads the profiles every 30 seconds, and a save wakes it at once.
- **Routes.** `GET` and `PUT /api/v1/configuration/properties/{id}/daikin-local`. A member of another property gets 404, a Viewer or Operator 403, and a stale revision 409.

**Precedence**, applied by the worker on every pass:

1. `DaikinLocal:Enabled=false` set **explicitly** in User Secrets, the environment (`DaikinLocal__Enabled=false`) or a deployment file is the installation-wide emergency switch. It wins over every profile, for example on a server that cannot reach the units' LAN. `appsettings.json` deliberately does not set `Enabled`, so the shipped default is not an override.
2. Otherwise, if any property has a profile, the enabled profiles are read together (all their units, the shortest interval). The installation configuration is then ignored.
3. Otherwise `DaikinLocal:*` from the configuration applies, as in 0086 (Settings shows it marked as not yet imported).
4. Without a profile or configuration, it stays off.

**Import** the existing configuration once, while it is still in place. The command creates one profile per property of the listed devices. It reports *would create* in a dry run, then *created*, and *unchanged* on a rerun. A different existing profile needs `--replace-revision=<revision>`. Invalid settings, an unknown device or a unit of another property stop it without writing.

```powershell
dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin-local --dry-run
dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin-local
```

After the import, `DaikinLocal:Enabled`, `DaikinLocal:PollSeconds` and `DaikinLocal:Devices:*` in User Secrets are redundant and may be removed later (they are not read while a profile exists). Keep `DaikinLocal:Enabled=false` only where it serves as the emergency switch.

The link between an address and a device is explicit: there is no discovery and no matching by name. On every successful `basic_info`, the unit's `name` (URL-decoded, case and spacing ignored) must equal the device's ONECTA name or its custom display name. If it does not, for example because DHCP gave the address to another unit:

- a warning is logged once;
- nothing is stored from that address until the names match again;
- the card says the local address belongs to a unit with another name.

A DeviceId that is not a current Daikin air conditioner is not read, and a warning is logged once. Invalid effective settings keep the adapter off, with one warning (event 6300). Events 6301 and 6304 log the effective state (on with N units, or off) when it changes, and 6303 logs that the emergency switch is set.

The previous configuration-only setup (before 0088) still works for an installation without profiles:

```powershell
# From the repository root. Replace <kitchenId> and <room1Id> with the internal device numbers.
$api = 'src/backend/HomeAutomation.Api'
dotnet user-secrets set --project $api 'DaikinLocal:Enabled' 'true'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:0:Host' '192.168.0.110'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:0:DeviceId' '<kitchenId>'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:1:Host' '192.168.0.121'
dotnet user-secrets set --project $api 'DaikinLocal:Devices:1:DeviceId' '<room1Id>'
# Restart the API, then import it as above.
```

**Recommendation:** reserve both addresses in the router (DHCP reservation by MAC). The name check prevents wrong data but cannot follow a moved unit.

## Worker, back-off and missing VPN

- **Separate worker.** `DaikinLocalWorker` is separate from the ONECTA worker, whose polling, quota, manual commands and confirmation are unchanged.
- **Requests.** Each pass reads the due devices one after another, so an address never receives parallel requests.
- **Failures.** A failure on one device backs off only that device: 2×, 4×, … the poll interval, at most 5 minutes (or the poll interval when that is longer). The other devices keep their cadence.
- **Unreachable means "local source unavailable", not "device offline".** The adapter never writes connectivity, device state or offline events. A network error only makes the local source unavailable.
- **Logging.** The API logs one Information message when the local source changes between reachable and unavailable (events 6313/6314), not one per request. Without a VPN the backend cannot see 192.168.0.x: expect a single "unavailable (timeout)" or "unreachable" line after startup, then silence.
- **No migration.** Local readings and the profiles use the existing tables (profiles need migrations 014–016).

## Which value is shown

One rule, `SourceSelection.Pick`, serves:

- the Daikin page;
- `/state` and device availability;
- the dashboard (including logical tiles);
- the alert catalog and evaluation.

The rule, for each metric:

1. a reading still inside its own stream's freshness window wins over one that is not;
2. among those, the newest wins;
3. on a tie, the local one wins.

**Freshness windows:**

- `daikin-local`: `2 × PollSeconds + 30 s` (150 s by default), also its history hold;
- ONECTA: `Daikin:FreshMinutes`, as before.

When the local source is unavailable or stale, ONECTA is shown without any error.

**The card.** It shows **Локално · преди 20 s** or **Облак · преди 6 мин**. The tooltip says why, for example "Локалната връзка не е достъпна.", "Локалните данни са стари." or "Облачните данни са по-нови от локалните.". It also gives the full local time. Details shows the source as well. Controls, command eligibility and confirmation always use ONECTA's snapshot.

**Automations.** Automation triggers read the alert signal reader, so they see the same value. The automation guard "device already in that state" and the manual-command checks still read ONECTA's snapshot. That is deliberate: commands go through ONECTA, so their preconditions stay ONECTA's.

## History

- **Hold.** `daikin-local` has its own hold (`2 × PollSeconds + 30 s`) in `TelemetryHoldPolicy`, so rollups bridge only one missed poll.
- **Preferred stream.** For physical and logical history, ONECTA remains the preferred stream (`SourcePriority`: Tuya sensor reports 0, others 1, `daikin-local` 2). That avoids gaps while there is no VPN.
- **Choosing the local stream.** On the History page, a **Поток** selector appears when a device has both streams. Choosing "Локално (LAN)" sends `source=daikin-local` to `GET …/logical-devices/{id}/history`. Assignments without a local stream keep their preferred one.

**Making `daikin-local` preferred later** (once a VPN gives continuous local data):

1. In `TelemetryHistoryReader.SourcePriority`, give `daikin-local` a value lower than ONECTA's, for example 0.
2. Rerun the rollups for the affected range with the existing backfill command, if older buckets should switch streams.
3. Consider a gap-aware merge before doing it. Streams are never merged today, so periods without the LAN would then show as gaps.

## Out of scope

- **Commands.** `set_control_info` and every other write are deliberately out of scope. All control stays on ONECTA with its confirmation and audit.
- **Other units.** The GPF/DGC modules and the Altherma have no usable local API.
