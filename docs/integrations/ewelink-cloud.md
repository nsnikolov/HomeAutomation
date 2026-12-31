# eWeLink Cloud discovery and monitoring

The integration uses the CoolKit Developer OpenAPI with one locally designated account operator. Account access is working for the installed property. Monitoring is read-only by default. [CoolKit OAuth API](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md) · [eWeLink Developer Center](https://dev.ewelink.cc/)

## Verified contract

| Area | Home Automation behavior |
| --- | --- |
| Consent | Open the CoolKit authorization page with the documented HMAC-SHA256 signature. Authenticate and approve in the provider's browser UI. |
| Callback | Check the browser's secure correlation cookie, single-use state, and the original operator's property membership. Exchange the short-lived code immediately against an allowlisted host for the returned region. |
| Tokens | Use signed JSON for code exchange and refresh. Check expiration, keep rotated credentials encrypted using the existing ASP.NET Core Data Protection key ring, and bind them to the local owner and app ID. |
| Discovery | Read paged lists for every enumerated home and include the current home if its ID is separately reported. Deduplicate by stable provider identity, prefer owned copies, and skip groups. |
| Ingestion | Persist assigned relay states and reachability in existing telemetry. Keep verified numeric fields in the device's existing JSON snapshot and register supported capabilities as read-only. |
| Disconnect | The local UI removes stored token access and stops eWeLink sync while retaining assignments and history. Use eWeLink's own account controls if upstream access also needs revocation. |

## Discovery and capability-based measurements

A read-only inventory query on 2026-11-23 found five PSF-X67 devices and one THR320D. The latest normalized snapshots contained power, voltage and current for all five PSF-X67 devices and 12.9 °C and 100% RH for THR320D. Each device also had relay support. The account reported a partial inventory, and Thermostat Bidon was absent. The scan covers the enumerated families and any separately reported current home, and accepts owned and shared device records with a usable identity regardless of UIID. CoolKit documents that its brand and app entitlements can cause reported totals to exceed returned rows. Saved snapshots omit the original page counts and rejected rows, so the thermostat's specific cause remains unverified. [CoolKit Get Thing List](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#get-thing-list)

| Protocol | Snapshot keys | Interpretation and availability |
| --- | --- | --- |
| Thermostat UIIDs 15 and 181 | `params.currentTemperature`, `params.currentHumidity`, `params.sensorType` | Decimal strings in °C and % RH with no divider. Exact THR320D and THR316D models can select the thermostat parser if UIID is omitted. Known probe metadata preserves supported rows when a value is missing. Humidity requires a relative-humidity probe, which excludes soil moisture and temperature-only probes. |
| Meter UIIDs 5 and 32 | `params.power`, `params.voltage`, `params.current` | Decimal strings already in W, V and A. Each row requires an actual recognized measurement. A previously verified reading can remain visible as last known. |
| Energy | `oneKwhData`, `hundredDaysKwhData` in the UIID 5/32 protocol | CoolKit documents an interval counter and a separate device-request response for daily history. A verified passive daily counter or lifetime total is unavailable for this account. Daily history needs a `hundredDaysKwh` request sent to the device, which the adapter sends only from the manual [energy-history probe](#manual-energy-history-probe-hundreddayskwh). Since prompt 0075, cards show **Днес** from `device_energy_days`: History's integration of stored active-power reports over covered time, recomputed about every 15 minutes, labelled as an estimate with its coverage (a number only at 50% coverage or more). A device energy counter series would be preferred as measured energy. |

The adapter reads numeric values from online snapshots. Cards show only supported rows and distinguish Unavailable from last known values. Unchanged values keep their original receipt time because the inventory API supplies no verified per-measurement timestamp. The adapter writes no numeric history from these snapshots. The existing inventory poll already supplied the installed THR320D values, so a dedicated status call is unnecessary. For an account that omits those fields, CoolKit documents a separate authorized GET `/v2/device/thing/status` that can request `currentTemperature`, `currentHumidity` and `sensorType` for a discovered device. Coverage through that endpoint would need separate verification; it is outside ordinary polling. [CoolKit UIID protocols](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md) · [Sonoff TH Elite](https://sonoff.tech/en-us/products/sonoff-th-elite-smart-temperature-and-humidity-monitoring-switch) · [CoolKit device status](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#get-device-or-group-status)

Set `Ewelink:InventoryDiagnostics` to `true` locally for a normal poll. The logs report home coverage, page totals, reasons for rejected rows and pagination stops, duplicate counts, allowlisted models, UIIDs, known parameter names and JSON types, and supported capabilities. Unknown model strings are grouped as `other`. Device names, IDs, values and arbitrary field names are omitted. Compare the reported totals with received counts to distinguish provider omissions from local filtering. If CoolKit omits a device, confirm its family, brand and app entitlement with the vendor. The setting adds no provider requests.

## Passive WebSocket telemetry

Enable the listener on the backend with `Ewelink:EnableWebSocket=true`. It is off by default and uses the existing OAuth connection. In Windows development, run the following and restart the backend.

```powershell
dotnet user-secrets set "Ewelink:EnableWebSocket" "true" --project src/backend/HomeAutomation.Api
```

Allow the next scheduled sync or use **Force Refresh** when available. The listener obtains the account key from the OAuth family listing, stores it in the existing encrypted token envelope, and uses the regional CoolKit dispatch service and authenticated `userOnline` handshake with standard TLS certificate validation. Dispatch counts against the existing request budget and respects provider cooldowns. The listener holds one connection for the linked account in the backend process. It reconnects with bounded backoff and uses the token refreshed by scheduled HTTP synchronization. The five-minute poll and Force Refresh remain available. [CoolKit OAuth API and WebSocket handshake](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#real-time-control-device)

The app accepts recent timestamped device reports for assigned, owned power-detection devices (UIID 5 or 32, such as the PSF-X67) and THR320D (UIID 181) devices. It keeps unaffected fields intact and rejects older or duplicate values per field. Verified observations are written through the existing telemetry store and delivered to the assigned property via SignalR. Cards display the reading time and mark recent push data **Live**. Older push data appears as **Last known**. Electrical readings returned by ordinary HTTP discovery appear as cloud snapshots. Relay push reports are for monitoring. The existing HTTP readback and audit pipeline continue to confirm manual commands.

CoolKit also sends UIID 32 electrical updates without a timestamp. For an authenticated device update for an owned, assigned, online UIID 5 or 32 meter, the backend uses UTC receipt time for the electrical fields when `ts`, `d_seq` and `sequence` are absent. The card labels these times **Server received**, and MySQL stores the provenance on each such sample. Fresh provider-timestamped readings retain priority. Each field keeps its ordering watermark, and unchanged receive-time values are deduplicated. Frames with an invalid, stale or future timestamp are rejected. Relay processing still requires the original provider sequence timestamp. [CoolKit device-update envelope](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md)

Apply migration 010 using the [existing Windows migration workflow](../../README.md#apply-migrations-and-provision-a-viewer) with `--migrate` alone. This adds nullable `telemetry_samples.timestamp_source` for receipt-timed history. Existing reports and polling remain available before migration; the WebSocket trace records `reject.receiveTimeSchemaRequired` if a receipt-timed sample arrives before the migration.

CoolKit describes UIID 32 power monitoring using the UIID 5 reporting behavior. That protocol publishes changes in watts, volts and amps during a device activation window initiated by the `uiActive` command. Passive power, voltage and current updates therefore depend on whether the device is already reporting and CoolKit forwards those reports to this OAuth app. With live electrical activation off, the listener sends the account handshake and heartbeat only. [CoolKit UIID 5 and 32 protocols](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md#uiid32-power-detection-plug-overload-alarm)

On 2026-11-23, the existing developer APPID and saved OAuth grant passed regional dispatch, the TLS upgrade and `userOnline` authentication. A 70-second probe window produced zero eligible PSF-X67 electrical reports and zero eligible THR320D temperature reports. Live measurement delivery on this account remains unverified.

If the feed is quiet, check for **eWeLink WebSocket authenticated** after the next successful inventory sync. A deferred connection logs only the stage outcome, HTTP status, and CoolKit code where available. Check the APPID entitlement with CoolKit if dispatch or authentication is rejected. If authentication succeeds and only snapshot readings appear, the account may be receiving no eligible timestamped device reports. Set `Ewelink:EnableWebSocket` to `false` and restart to use HTTP polling alone.

### Operator-viewed electrical reporting

Live electrical activation defaults to off. With `Ewelink:EnableWebSocket` enabled, an operator can also enable reporting activation and restart the backend.

```powershell
dotnet user-secrets set "Ewelink:EnableLiveElectricalReporting" "true" --project src/backend/HomeAutomation.Api
```

Open the eWeLink page as the linked account's authorized operator. The backend sends only `{"uiActive":60}` to eligible owned, assigned and recently seen online UIID 5 or 32 meters, such as the PSF-X67. It reuses the account socket, limits activation to eight meters and renews each meter approximately every 50 seconds. Visible tabs renew a shared server-side viewing lease every 10 seconds. Leaving or hiding the page releases that tab's lease. If the stop message is lost, the lease expires after 25 seconds and any existing device activation expires naturally. Provider commands are paced and charged to the shared regional budget. The last 5,000 requests in that budget are reserved for existing operations, including HTTP reconciliation. Since Milestone 7D, electrical activations also pause until the next UTC midnight once a day reaches 1,406 requests. Five-minute polling, manual relay permissions and inverter protection stay in place. [CoolKit activation parameters](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md#uiid5-power-detection-single-channel-plug) · [CoolKit WebSocket update and acknowledgement](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#websocket-update-device-status)

An accepted activation can remain **Waiting for a measurement change**. CoolKit documents change thresholds of 2 W, 5 V and 0.03 A. A fresh timestamped report updates the applicable rows and leaves the other rows intact. Cached electrical snapshots appear as last known. CoolKit code 504 ("the device does not respond") now backs off only that meter. Any other rejection is shown on the card and in the backend log with the provider code, and activation stops for the backend process. An unacknowledged command (no reply within 4 seconds) backs off only that meter (1 minute, doubling up to 6 hours), with or without background collection. Three in a row reconnect the account socket. Before prompt 0087 the viewer-only path stopped activation for the whole backend process here, so one slow reply froze every meter's power until a restart. Setting `Ewelink:EnableLiveElectricalReporting` to `false` leaves passive WebSocket telemetry available. The activation path was verified with mock responses. Live acceptance for the installed meters remains unverified.

### Background electrical collection (Milestone 7D)

Before Milestone 7D, electrical history was recorded only while an operator kept the eWeLink page open, because only that page caused `uiActive` to be sent. Meters report power, voltage and current only during those windows, and HTTP inventory values carry no measurement time. With background collection enabled, the backend itself opens one 60-second reporting window per eligible meter per interval over the existing account socket, with or without a browser. The [design note](../architecture/13-ewelink-electrical-collection.md) covers the root cause, budget table, retries, timestamps and coverage.

Collection is off by default. It sends only `{"uiActive":60}`, never relay or energy-counter commands, and stores only device-originated reports. With one window every 15 minutes, history coverage stays partial and estimated energy is marked partial. That reflects what the meters report; nothing is interpolated.

**Deploy safely**, with explicit approval and during a planned restart:

1. Back up as usual. No migration is needed beyond 010, which the receipt-time samples already require.
2. Keep `Ewelink:EnableWebSocket=true`. Set `Ewelink:ContinuousElectricalCollection=true` and, optionally, `Ewelink:ElectricalCollectionSeconds` (300–3,600, default 900).
   - With legacy configuration, use User Secrets or environment variables, for example:

     ```powershell
     dotnet user-secrets set "Ewelink:ContinuousElectricalCollection" "true" --project src/backend/HomeAutomation.Api
     ```

   - With a vault-backed eWeLink profile, set the value in the legacy configuration and repeat the documented [vault import](../architecture/09-configuration-vault.md) as a dry run first. Profiles imported before 7D load with collection off.
3. Restart the backend at a planned time. Close every browser tab for the property.

**Verify over 24 hours with no browser connected.** These checks read only local logs and the local database; they make no provider calls and show no credentials.

1. Confirm `eWeLink electrical collection mode backgroundWindows` and then `eWeLink WebSocket authenticated` in the API output.
2. Every 15 minutes, `eWeLink electrical collection summary` reports:
   - eligible meters, and meters with a persisted observation in the period;
   - the effective interval and the seconds since the last accepted activation;
   - each meter's last-observation age, plus `activationAccepted`, `deviceUnavailable` and `electricalSamplesPersisted` counters.

   Growing `activationAccepted` with `electricalSamplesPersisted=0` means the meters accept windows but send no reports, for example because the load is steady.
3. With a read-only MySQL account, count the receipt-timed electrical samples per device for the last 24 hours:

   ```sql
   SELECT d.name, s.metric, COUNT(*) AS samples, MAX(h.observed_at_utc) AS latest_utc
   FROM telemetry_samples h
   JOIN telemetry_series s ON s.id = h.series_id
   JOIN device_endpoints e ON e.id = s.endpoint_id
   JOIN devices d ON d.id = e.device_id
   WHERE s.source_key = 'ewelink' AND s.metric IN ('ActivePower','Voltage','Current')
     AND h.observed_at_utc >= UTC_TIMESTAMP() - INTERVAL 24 HOUR
   GROUP BY d.name, s.metric ORDER BY d.name, s.metric;
   ```

4. Confirm the daily request count stays under the share. The total includes HTTP polling.

   ```sql
   SELECT region, day_utc, requests FROM ewelink_request_days ORDER BY day_utc DESC LIMIT 3;
   ```

5. Open History only after the 24-hour window and check that gaps and partial coverage appear between windows.

To roll back, set `Ewelink:ContinuousElectricalCollection=false` (or remove it) and restart. Stored samples remain.

### Trace electrical reports

For a temporary local trace, set `$env:Ewelink__WebSocketDiagnostics = 'true'` in the PowerShell session that launches the backend and restart it. Open the eWeLink page as the linked operator, append `?ewelinkDiagnostics=1` to its URL, and keep it visible across at least one renewal. Compare the backend's **eWeLink WebSocket trace** summaries with **eWeLink SignalR trace** and **eWeLink React trace** in the browser console. These summaries contain counts, recognized field names and JSON types, and fixed reason codes. They omit credentials, device and property identities, measurements and timestamps.

| Read the counters in order | Interpretation |
| --- | --- |
| `activationAccepted` → `electricalFrames` | CoolKit acknowledged activation. Electrical frames count payloads with documented `power`, `voltage` or `current` keys before application filtering. Update frames without those keys are counted separately under `updateFrames.params.*`. Compare at least one interval that includes actual load changes. |
| `queuedElectricalFrames` → `matchedInventory` → `mappedElectricalSamples` | The trace identifies rejected senders, account keys, identities, formats, timestamps and property checks. Duplicate and out-of-order readings are counted per electrical field. Electrical reports are ordered by provider observation time independently of undated HTTP snapshots. |
| `acceptedElectricalFrames` → `persistedElectricalSamples` → `cardSnapshotsSaved` → `signalRSent` | `acceptedServerReceivedFrames` identifies accepted receipt-timed frames. History and the card snapshot have separate write outcomes. The hub sends a property-scoped invalidation after both writes. A completed hub send is recorded independently of browser receipt. |
| `electricalNotices` → `refreshes` → `liveRows` | The browser saw a telemetry invalidation, refreshed the eWeLink query and rendered fresh electrical rows. Other eWeLink notices include activation status changes. |

Remove the query parameter to stop browser tracing. Remove the environment override with `Remove-Item Env:Ewelink__WebSocketDiagnostics` and restart the backend to stop server tracing.

CoolKit describes `beginIndex` as an item sequence cursor and `total` as the number of things, including groups. The documentation does not define a short page as the end of the inventory. When the known total exceeds the number of unique indexes seen, the adapter can follow an advancing cursor from a short page. It retains the last valid total if a later page omits it. Pagination stops when the total is reached, the page is empty, the cursor cannot advance, a short page lacks a known total, or the request budget is spent. Until a later normal poll returns a usable seventh device, the missing thermostat's availability through CoolKit remains unverified. [CoolKit Get Thing List](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#get-thing-list)

CoolKit's documented browser flow does not advertise PKCE. The app follows its signed authorization-code exchange and uses server-held credentials, short-lived browser-and-user state, HTTPS, and CSRF protection on local management actions. Signed requests follow CoolKit's [official OAuth Postman example](https://raw.githubusercontent.com/CoolKit-Technologies/eWeLink-API/main/media/files/CoolKit_OAuth2.0_Postman_Demo.zip). Restrict the key-ring directory and omit OAuth callback query strings from proxy access logs. The local CUBE API is a separate contract.

The local session cookie uses `SameSite=Strict`, so the browser omits it on the top-level return from CoolKit. The callback checks the registered HTTPS origin, OAuth state, expiry, and the `Secure; HttpOnly; SameSite=Lax` correlation cookie. It consumes the pending consent once, looks up its original owner, and rechecks that owner's current operator role and property access before exchanging the code. The original owner and property come from the server-side record. The callback saves successful exchanges in the existing encrypted token vault and returns to the property page with a success or failure marker. Local management requests still require a session and a CSRF token. [ASP.NET Core SameSite and antiforgery](https://learn.microsoft.com/aspnet/core/security/anti-request-forgery?view=aspnetcore-10.0)

CoolKit documents a 30-second code lifetime and error `405` for an expired code. The backend exchanges the code as soon as the callback is validated and sends it only once. The request uses the callback's supported regional host, `POST /v2/user/oauth/token`, the `X-CK-Appid` header, and a Base64 HMAC-SHA256 signature over the exact UTF-8 JSON bytes. The JSON contains `code`, the configured `redirectUrl` used during authorization, and `grantType` set to `authorization_code`. On a rejection the backend logs the HTTP status and numeric CoolKit error when available. The prior generic `rejected` response leaves the actual upstream reason unknown. If the next operator-initiated attempt fails, check those two numbers in the backend logs. [CoolKit OAuth and token exchange](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md)

## Polling and limits

The default sync interval is five minutes. `Ewelink:PollMinutes` accepts 5 through 1440. One running backend serializes the integration and spaces outbound Cloud requests by at least one second. A scan uses at most 12 discovery calls, including the family list. A truncated or brand-filtered result is shown as partial. Discovery failures retain the previous readings and back off for at least 30 minutes, or longer when the configured interval or provider cooldown requires it. One safe read replay is allowed after refreshing an expired or rejected access token.

**Force Refresh** runs the same provider discovery and ingestion immediately if only the normal schedule is pending. It requires the account operator, access to the selected property, and CSRF validation. A running synchronization, an attempt in the past minute, a provider cooldown, or exhausted quota defers the request. The page reports its actual outcome and shows when the last scan started and last succeeded. Inventory diagnostics also run for forced scans when enabled.

CoolKit publishes a free-app quota of 50,000 requests per region per month and an IP limit of 300 calls per five minutes. At five minutes, an account that uses all 12 discovery calls per scan could exceed the monthly quota. Home Automation persists regional request counts in UTC day buckets covering at least 31 days and stops at 50,000. It counts token calls and replays and starts tracking when migration 007 is applied. Usage from other applications or before the migration remains subject to CoolKit's upstream quota. The integration honors HTTP 429 Retry-After and enforces a day-long default cooldown for provider error 412 or bare HTTP 403 when no retry time is supplied. [CoolKit OAuth limits](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#requirements-of-calling-interface-important)

An existing User Secrets or environment override still sets the effective polling interval. In a local Development backend, update or remove the User Secrets override and restart the backend.

```powershell
dotnet user-secrets set 'Ewelink:PollMinutes' '5' --project src/backend/HomeAutomation.Api
```

The environment variable `Ewelink__PollMinutes` takes precedence over User Secrets. Update it in the backend launcher or process environment, or remove it to use the underlying configuration.

## Manual energy-history probe (hundredDaysKwh)

A manual check, added in [prompt 0093](../prompts/0093-ewelink-hundred-days-kwh-probe.md), of a UIID 5/32 meter's statistics request. It writes no telemetry, no `device_energy_days` and no snapshot change. With the [daily archive](#daily-energy-history-archive) on, it also stores the closed days in `device_energy_measured_days`; otherwise it only displays them.

- **Where:** eWeLink page → an assigned meter's ⋯ menu → **Провери историята (100 дни)…**, then a confirmation („Ще бъде изпратена една заявка за статистика към това реле. Затворените дни се записват само ако архивът на дневната енергия е включен.“).
- **Who and which devices:** only the eWeLink account operator. The device must be owned (not shared), use UIID 5 or 32, be online with a fresh inventory, and be assigned to a property the operator can read. Anything else is refused before sending: `probeUnsupported`, `deviceOffline`, `notFound`, `forbidden`.
- **What is sent:** one WebSocket `update` with `params: {"hundredDaysKwh":"get"}` over the existing authenticated account socket (`Ewelink:EnableWebSocket`). The probe never uses HTTP or a second connection, and sends no other parameter, relay command or `oneKwh`. Without an open socket the answer is `socketUnavailable`.
- **Serialization:** the probe and `uiActive` share one command channel, which carries one request waiting for a reply at a time. A probe waits up to 6 s for an activation's acknowledgement (at most 4 s); an activation skips its turn while a probe waits.
- **Budget and limits:**
  - each probe is charged to the regional request budget, like an activation (daily electrical share, one-second pacing);
  - one probe per device per 10 minutes, in memory, so a second one answers `rateLimited` with `Retry-After`;
  - the endpoint is also limited per user to 10 requests per minute.
- **Waits:** an acknowledgement within 4 s, the data within 10 s in all. There is no retry.
- **Where the data can arrive:** in the acknowledgement's `config.hundredDaysKwhData`, or in a later message for the same device (`params` or `config`). A later device update still goes on to normal ingestion, which ignores the field. Replies with another sequence, device or account key are ignored.
- **Outcomes:** `ok`, `deviceUnavailable` (CoolKit 504), `rejected` (another code, shown), `timeout` (no acknowledgement), `noData`, `busy`, `invalidData`.
- **Format (confirmed on 2026-12-31, [prompt 0094](../prompts/0094-ewelink-measured-daily-energy-archive.md)):** 100 groups of three bytes `b0 b1 b2`, six hexadecimal characters each, newest first, so 100 days are 600 characters. kWh = `b0 + b1 / 10 + b2 / 100`: `b0` is the whole kilowatt-hours, `b1` and `b2` are one decimal digit each (0–9). For example, `0e0606` = 14 + 0.6 + 0.06 = 14.66. The live answer of Inverter In matched the app export for all 99 closed days (23.09–30.12.2026, 1079.74 kWh). An empty or incomplete string, more than 100 days, non-hexadecimal characters, or `b1`/`b2` above 9 (`invalidDigits`) is `invalidData` with the reason; the raw string is still shown. (The earlier SonoffLAN reading `b0 + 0xb1b2 / 100` was wrong.)
- **Dates:** index 0 is today, still open, in the property's time zone; index *i* is today − *i* calendar days. The device's `timeZone` parameter is shown when the last inventory had it.
- **Result:**
  - the raw string with a copy button;
  - totals for 7, 30 and 100 days and for the closed days (index 1 onward);
  - whether the closed days were archived;
  - a table of index, date, kWh and raw group.
- **Log:** one Information entry with the internal device id and name, length, number of days, 7- and 30-day totals and the raw string. It contains no tokens or account key.

`POST /api/v1/ewelink/{property}/devices/{device}/energy-history-probe` with `{"confirm": true}` (antiforgery required). The route lives under the existing eWeLink group, which enforces membership, the operator and antiforgery. Without `confirm: true` it answers 400.

## Daily energy-history archive

Added in [prompt 0094](../prompts/0094-ewelink-measured-daily-energy-archive.md). A relay keeps only its last 100 days and drops the oldest every day, so the archive copies the closed days into the database once a day. Each answer covers 99 closed days, so one successful fetch also fills any gap.

- **Switch:** `EwelinkEnergyHistory:Enabled`, default `false`. It also needs `Ewelink:EnableWebSocket`. On the NAS: `HA_EWELINK_ENERGY_HISTORY=true` in `.env`, passed as `EwelinkEnergyHistory__Enabled` by the compose file. `deploy.ps1` does not copy `compose.yaml`, so copy the updated file once first (`scp -O deploy/synology/compose.synology.yaml "${nas}:$base/compose.yaml"`, as in the [first transfer](../deployment/synology.md)). The Configuration Vault is not involved.
- **Table:** `device_energy_measured_days` (migration 032, optional for readiness): device, property, local date (key: device + date), kWh `DECIMAL(8,2)`, source `device` (`hundredDaysKwh`) or `export` (app export), `fetched_at_utc` or `imported_at_utc`, `updated_at_utc`, and the relay's `timeZone`. Index 0, today's open day, is never stored.
- **Schedule:**
  - a pass about a minute after start, then hourly and just after 00:30 local time; never between 23:50 and 00:30 (property time zone);
  - a meter is due when it has no successful fetch on the current local day;
  - eligibility is the probe's: owned, UIID 5/32, online with fresh inventory, assigned, not retired. Offline meters (the dismantled Heatpump) are skipped with one Information line per day;
  - one meter at a time, 30 s between requests, charged to the regional budget like the probe;
  - after `deviceUnavailable` (504), `timeout`, `noData` or `invalidData`, another try one hour later, at most three per meter per local day. A refusal before sending (socket down, budget, the 10-minute probe limit) is not a try;
  - when the manual probe already returned data for that meter on the same local day, the archive stores it without a new request. With the archive on, the probe stores its closed days too.
- **Writes:** a new day is inserted. A device value replaces an `export` value. A device value that differs from an earlier device value by more than 0.005 kWh updates it and logs a Warning with both values. Each fetch logs the new, updated, replaced-export and unchanged counts and the oldest and newest day.
- **Use:** daily device energy (`device_energy_days`, the eWeLink card, the energy report) takes a closed day's measured value as `measured` with coverage 1. Today and days without a measurement keep the power estimate, labelled „оценка“. The daily worker also computes yesterday when it has no row and fills gaps within the last 7 days.
- **History** ([prompt 0095](../prompts/0095-history-measured-daily-energy.md)): a relay with at least one archived day lists **Energy (kWh)** as a daily total from the relay (energy basis `providerDaily`, series id = − device id, source `ewelink-daily`). It exists only at daily resolution: a day with a row is `measured`, a day without one and today are `noData`, never zero; hourly and raw reads return `dailyOnly`. The period summary sums measured days only and counts the days with and without a measurement. At daily resolution, Active power also carries each day's measured total (`dailyMeasured`) beside the power estimate; the two are never added. For a logical device, a day with a replacement keeps no measured value (`deviceReplaced`), because a daily total cannot be split by time.

### Importing the app exports

The eWeLink app (Statistics → Export) exports the same 100 days as an .xlsx: month headings, a header row `date | consumption（kWh） | cost`, rows `yyyy.MM.dd | kWh | cost` and a `total` row; cost is ignored.

```powershell
dotnet run --project src/backend/HomeAutomation.Api -- --import-ewelink-export=<file.xlsx> --device=<devices.id> --exported-on=2026-12-31 --dry-run
```

- Only days from exported-on − 99 to exported-on − 1 are imported: older days are zeros outside the relay's buffer, and the export day is still open.
- Only missing days are inserted, with source `export`; a stored day (device or export) is never replaced.
- `--dry-run` reports the days that would be inserted and their sum, and writes nothing. Rerunning is safe.
- It needs migration 032. The commands for the four exports of 2026-12-31 are in [data/ewelink-exports/README.md](../../data/ewelink-exports/README.md).

## Manual relay control

Apply migrations 008 and 009 with the existing migration runner using the scoped migration account. Complete a normal inventory sync so the device's stored snapshot includes its UIID. The integration accepts owned, assigned PSF-X67 devices reporting UIID 32 and a single-channel relay. The THR320D remains read-only because no matching UIID 181 write contract was verified. Autonomous thermostat rules remain under eWeLink's control. [CoolKit device status](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/OAuth2.0.md#update-the-status-of-a-device-or-group) · [CoolKit UIID protocols](https://github.com/CoolKit-Technologies/eWeLink-API/blob/main/en/UIIDProtocol.md)

Both permission switches default to off. Enable the global setting in backend configuration, then restart the backend.

```powershell
dotnet user-secrets set 'Ewelink:EnableWrites' 'true' --project src/backend/HomeAutomation.Api
```

As the eWeLink operator, open the assigned property and select **Enable relay controls** on each eligible device you want to control. This stores a preference by internal device ID and reveals ON/OFF on that card. **Disable relay controls** revokes the opt-in. Existing `Ewelink:RelayWriteDevices` configuration entries are used for devices without a saved preference. A saved UI preference takes precedence, while `Ewelink:EnableWrites=false` disables all writes.

Command confirmation is a per-device setting, `devices.require_confirmation` (migration 022, default on for every device). It replaced the earlier name-based protection of Inverter In and Inverter out. When it is on, the page asks in a modal dialog before each ON or OFF, and the server refuses a request without `confirmed: true` (`relayConfirmationRequired`); the older `confirmedProtected` field is still accepted. Migration 023 turned it off once for the Countryside House boiler, matched by its stable inventory key. Only a property Owner changes it, from the card menu (turning it off asks first); each change is in the device audit. The relay command audit records `confirmation_required` and `confirmed`. Relay write enablement is separate and unchanged. Authorized operators can select ON or OFF when the relay state is fresh and the device is online. Each command is audited with the local actor, property, internal device ID, requested state, and outcome.

A command sends one signed-in device status POST using the OAuth bearer token. CoolKit acceptance starts a bounded targeted status GET. The app shows Pending while it waits, Confirmed when the returned state matches, Failed after a definitive rejection, and Unverified when the result is ambiguous or readback fails or disagrees. A returned relay state updates the card and telemetry. An unresolved command blocks further commands until normal discovery observes the relay again. The shared request budget, pacing and cooldown apply to both calls.

## Connect after approval

1. Confirm that the approved Personal Developer application can use OAuth, refresh, family discovery, and thing inventory in the account's region. Record the documented quota and the device/brand entitlement. Obtain its own App ID and app secret.
2. Register the exact HTTPS callback. On the existing Windows HTTPS development origin, use `https://ha-dev.britishlab.org:5443/api/v1/ewelink/callback` if CoolKit accepts that origin. Otherwise use an approved HTTPS origin that reaches the same Home Automation backend. Start from that same origin after registering it. Confirm the redirect registration and entitlement in the Developer Center before connecting.
3. Apply the repository migrations through the existing runner with the scoped migration account and dedicated Home Automation schema. eWeLink requires migrations 004, 007, 008 and 009. Use the [Windows migration setup](../../README.md#apply-migrations-and-provision-a-viewer) with `--migrate` alone for an existing installation. Preserve the existing local Data Protection key ring.
4. From the repository root, set Development User Secrets. Supply the registered callback and an existing local operator email that has access to the intended property.

   ```powershell
   @{
       'Ewelink:AppId' = Read-Host 'Approved eWeLink App ID'
       'Ewelink:AppSecret' = [System.Net.NetworkCredential]::new('', (Read-Host 'eWeLink app secret' -AsSecureString)).Password
       'Ewelink:RedirectUri' = Read-Host 'Registered HTTPS callback URL'
       'Ewelink:OperatorEmail' = Read-Host 'Existing local operator email'
       'Ewelink:PollMinutes' = 5
   } | ConvertTo-Json -Compress | dotnet user-secrets set --project src/backend/HomeAutomation.Api
   ```

5. Restart the backend normally. On the registered HTTPS origin, sign in as the local operator. Select the intended property, open **eWeLink Cloud**, and use **Connect account**. Complete consent in the same browser. The backend completes the exchange on return. If the app prompts for local sign-in, sign in as the same operator to view the result. Review discovered devices before assigning them to properties and rooms. For a partial result, check the provider's brand coverage and pagination.
6. Compare reachability and relay state with the eWeLink app. Record sanitized UIIDs and parameter names needed to validate temperature, humidity, and automation status. Keep credentials, complete provider replies, and account identifiers out of diagnostics.
