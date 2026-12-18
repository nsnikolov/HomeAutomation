# Home Automation on a Synology NAS

This guide moves the Windows development installation to a Synology DS225+ (linux/amd64, DSM 7, Container Manager) in Sofia, and covers routine updates afterwards. The NAS is reached only over a VPN. No router port is opened.

The files are in [deploy/synology/](../../deploy/synology/):

| File | Purpose |
| --- | --- |
| [compose.synology.yaml](../../deploy/synology/compose.synology.yaml) | Project for Container Manager: `db` (MySQL 8.4), `migrate` (`--migrate`, no bootstrap), `app`. It uses an image loaded on the NAS and never builds. |
| [.env.synology.example](../../deploy/synology/.env.synology.example) | Variable names with empty secret values. It is copied to `${HA_BASE}/.env` and filled in on the NAS only. |
| [mysql-init/01-accounts.sh](../../deploy/synology/mysql-init/01-accounts.sh) | Runs once on an empty data folder. It narrows the migration account and creates the runtime account (`SELECT, INSERT, UPDATE, DELETE`) and the backup account (read-only). |
| [build-image.ps1](../../deploy/synology/build-image.ps1) | On Windows: `docker build --platform linux/amd64` and `docker save` into `artifacts/synology/` with a SHA-256 checksum. |
| [export-database.ps1](../../deploy/synology/export-database.ps1) | On Windows: the 0088 grant check, then `mysqldump` for the first transfer. |
| [deploy.ps1](../../deploy/synology/deploy.ps1) | On Windows: a routine update over SSH, with a backup before the migration, a health check and automatic rollback of the app image. |
| [nas-remote.ps1](../../deploy/synology/nas-remote.ps1) | Used by `deploy.ps1`: builds each NAS step as an LF-only `/bin/sh` script, sends it to ssh's standard input, and checks an image archive against its `.sha256`. |
| [backup-mysql.sh](../../deploy/synology/backup-mysql.sh) | On the NAS: a daily dump for DSM Task Scheduler, kept for 14 days. `deploy.ps1` also runs it before each migration. |

`artifacts/` (images, database exports) and every `.env` except the examples are ignored by Git. An export contains the whole database. Keep it on encrypted storage and delete it after the transfer.

## What differs from Windows

- **Configuration.** The NAS uses only the database settings, the configuration vault key and directory, `ConfigurationVault:Providers:{growatt,daikin,ewelink,tuya}:Source=Vault`, the Growatt `PropertyId` when the Growatt profile is property-scoped, `DaikinLocal__Enabled=false` and the reverse proxy settings. With every provider on `Vault` and the grants converted by prompt 0088, no legacy provider setting is read: no `Daikin:*`, `Ewelink:*`, `Tuya:*` or `Growatt:*` secrets, no `Daikin:TokenKey` and no old Data Protection key ring.
- **Fail-closed behavior is unchanged.** If a grant were still in the previous format, startup would stop with a diagnostic naming `--reencrypt-provider-grants`. The export script checks for 0 such grants before it dumps.
- **Data Protection.** The NAS starts with a new, empty key ring in `${HA_BASE}/dataprotection`. Its only role now is sign-in and antiforgery cookies. **Everyone signs in once** on the NAS with the same accounts and passwords, which come with the database.
- **Browser state is per origin.** The new address starts with default widget views and device-list preferences kept in localStorage. Push notifications must be subscribed again from the new address. Remove the old phone entry under Alerts → Notification settings.
- **DaikinLocal stays off** (`DaikinLocal__Enabled=false` in compose). The two LAN units are in Sturgel. See [later: DaikinLocal over a VPN](#later-daikinlocal-over-a-vpn-to-sturgel).
- **Production environment.** Settings edits need HTTPS (`Request.IsHttps`). Host filtering allows only `localhost`, `127.0.0.1` and `HA_PUBLIC_HOST`. Forwarded headers are accepted only through the [reverse proxy settings](#reverse-proxy-settings).

## Prepare Windows

1. Install **Docker Desktop** (WSL 2 backend). Docker is needed only to build the image; this repository was prepared without Docker, so the first build is also the first real test of the image.
2. Use the **Windows OpenSSH client**. `ssh -V` should report `OpenSSH_for_Windows_9.x` or newer; `deploy.ps1` uses `scp -O`.
3. Check that the working tree has no uncommitted tracked changes: `git status --untracked-files=no`. The image tag is the short commit hash.

## Prepare SSH on the NAS

1. **A dedicated DSM user**, for example `hadeploy`. DSM allows SSH only to members of the `administrators` group, so the user has to be one. Give it a long random password stored offline. Under Control Panel → User & Group → `hadeploy` → Applications, deny every application, so the account cannot use the DSM web interface or File Station.
2. **Enable SSH**: Control Panel → Terminal & SNMP → Enable SSH service. Keep port 22 inside the VPN; no router forwarding.
3. **Enable user homes**: Control Panel → User & Group → Advanced → Enable user home service. sshd rejects keys in a home that is group- or world-writable.
4. **Create a key on Windows** (PowerShell). Use a passphrase and the Windows ssh-agent:

   ```powershell
   ssh-keygen -t ed25519 -f "$HOME\.ssh\synology_deploy" -C "homeautomation deploy"
   Get-Service ssh-agent | Set-Service -StartupType Automatic
   Start-Service ssh-agent
   ssh-add "$HOME\.ssh\synology_deploy"
   ```

5. **Install the public key.** This is the only step that asks for the DSM password. On the first connection, compare the host key fingerprint with the one the NAS shows (`ssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub` in a DSM console):

   ```powershell
   Get-Content "$HOME\.ssh\synology_deploy.pub" | ssh hadeploy@<nas> "mkdir -p ~/.ssh && chmod 700 ~/.ssh && cat >> ~/.ssh/authorized_keys && chmod 600 ~/.ssh/authorized_keys && chmod 755 ~"
   ssh -i "$HOME\.ssh\synology_deploy" hadeploy@<nas> "echo key login works"
   ```

   Permissions: home at most 755, `~/.ssh` 700, `authorized_keys` 600.

6. **Docker access.** Two options:

   | Option | How | Risks and DSM updates |
   | --- | --- | --- |
   | **Restricted sudo (recommended)** | `sudo vi /etc/sudoers.d/hadeploy` with the single line `hadeploy ALL=(root) NOPASSWD: /usr/local/bin/docker, /usr/local/bin/docker-compose`, then `sudo chmod 440 /etc/sudoers.d/hadeploy`. | Docker access is root-equivalent either way: a container can mount the whole disk. sudo limits the password-less commands to the two binaries and logs each call. A DSM update can remove the file. `deploy.ps1` then stops at the first step with `sudo: a password is required`; recreate the file. |
   | Group on `docker.sock` | `sudo synogroup --add docker hadeploy`, then `sudo chown root:docker /var/run/docker.sock`. | The same root-equivalent power, without any log. Container Manager recreates the socket on every restart or update, so the group is lost silently and deploys fail until it is reapplied. |

   With the sudo option `deploy.ps1` uses `sudo -n` and never asks for a password. With the group option, pass `-NoSudo`.

## Folders and owners

Run these over SSH on the NAS (`HA_BASE` defaults to `/volume1/docker/homeautomation`; the `docker` shared folder exists once Container Manager is installed):

```sh
HA_BASE=/volume1/docker/homeautomation
sudo mkdir -p $HA_BASE/mysql $HA_BASE/dataprotection $HA_BASE/vault-keys $HA_BASE/backups $HA_BASE/images $HA_BASE/mysql-init
sudo chown hadeploy:administrators $HA_BASE $HA_BASE/images $HA_BASE/mysql-init $HA_BASE/backups
sudo chmod 750 $HA_BASE
sudo chmod 700 $HA_BASE/backups
sudo chmod 755 $HA_BASE/mysql-init
sudo chown 999:999 $HA_BASE/mysql && sudo chmod 700 $HA_BASE/mysql                      # mysql user in mysql:8.4
sudo chown 1654:1654 $HA_BASE/dataprotection && sudo chmod 700 $HA_BASE/dataprotection   # app user in the aspnet image
```

| Folder | Container | Owner (UID:GID) | Mode |
| --- | --- | --- | --- |
| `mysql/` | db, `/var/lib/mysql` | 999:999 (`mysql`). The image also fixes ownership on start. | 700 |
| `dataprotection/` | app, `/app/keys`, read-write | 1654:1654 (`app`, `$APP_UID` of the .NET images) | 700 |
| `vault-keys/` | app, `/run/vault-keys`, read-only | 1654:1654 | folder 500, `*.key` 400 |
| `backups/` | not mounted | `hadeploy`; the root task writes there too | 700 |
| `mysql-init/` | db, `/docker-entrypoint-initdb.d`, read-only | `hadeploy`; MySQL reads it as UID 999 | folder 755, file 644 |
| `images/`, `.env`, `compose.yaml` | none | `hadeploy` | `.env` 600 |

DSM shared folders carry Synology ACLs. Check the effective POSIX owner and mode with `ls -lnd $HA_BASE/*`; the containers only see the numeric owner.

## First transfer

Do the steps in this order. Steps 1–4 can be done days in advance; steps 5–12 are the cutover.

### 1. Copy the project files

From the repository root on Windows:

```powershell
$nas = 'hadeploy@<nas>'
$base = '/volume1/docker/homeautomation'
scp -O deploy/synology/compose.synology.yaml "${nas}:$base/compose.yaml"
scp -O deploy/synology/backup-mysql.sh "${nas}:$base/backup-mysql.sh"
scp -O deploy/synology/mysql-init/01-accounts.sh "${nas}:$base/mysql-init/01-accounts.sh"
scp -O deploy/synology/.env.synology.example "${nas}:$base/.env"
ssh $nas "chmod 600 $base/.env && chmod 644 $base/mysql-init/01-accounts.sh"
```

### 2. Fill in `.env` on the NAS

Edit `${HA_BASE}/.env` over SSH (`vi`). Generate each database password on the NAS with `openssl rand -hex 24` (letters and digits only, as the init script requires). Do not reuse the Windows passwords. Set:

- `HA_DB_NAME`: the schema name to use on the NAS. It does not have to match the Windows `Database:Name`; the dump has no schema name in it.
- `ConfigurationVault__ActiveKeyId`: the same as `ConfigurationVault:ActiveKeyId` on Windows.
- `ConfigurationVault__Providers__growatt__PropertyId`: the same value as on Windows, or empty for a global Growatt profile.
- `ConfigurationVault__AdministratorUserId`: the same as on Windows, if set there.
- `HA_PUBLIC_HOST` and the `ReverseProxy__*` values from [VPN access](#vpn-access-and-https).
- Leave `HA_VERSION` empty for now.

### 3. Build and load the image

On Windows:

```powershell
.\deploy\synology\build-image.ps1
scp -O artifacts/synology/homeautomation-<tag>.tar.gz artifacts/synology/homeautomation-<tag>.tar.gz.sha256 "${nas}:$base/images/"
```

Load it either in Container Manager → Image → Add → Add from file, or over SSH:

```sh
cd /volume1/docker/homeautomation/images && sha256sum -c homeautomation-<tag>.tar.gz.sha256
gunzip -c homeautomation-<tag>.tar.gz | sudo docker load
```

Set `HA_VERSION=<tag>` in `.env`.

### 4. Change the OAuth redirect URIs (Daikin and eWeLink)

The redirect URIs are stored in the imported **vault profiles** (`operational_settings`, `RedirectUri`), copied from `Daikin:RedirectUri` and `Ewelink:RedirectUri` at import. Settings does not edit them. They are not part of the linked identity (client ID and operator email), so changing them does **not** require disconnecting the account.

They matter only for a **new** consent: token refresh never sends the redirect URI, so the existing grants keep working on the NAS without any change. The callback also has to arrive on the same origin as the browser that starts the connection, and the eWeLink start checks that the current host equals the redirect authority.

To prepare the NAS for a later reconnect:

1. Register `https://<public host>/api/v1/daikin/callback` in the Daikin Developer Portal and `https://<public host>/api/v1/ewelink/callback` in the CoolKit developer center. If a portal accepts only one URI, replacing it means Windows can no longer start a new consent. That matters only for a rollback that needs a reconnect.
2. On Windows, set the new values in User Secrets (`Daikin:RedirectUri`, `Ewelink:RedirectUri`). Keep the other legacy values, because the import reads the complete legacy section.
3. Re-import with an explicit revision, from the repository root:

   ```powershell
   dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin --dry-run      # reports the revision and "existing values differ"
   dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=daikin --replace-revision=<revision>
   dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=ewelink --dry-run
   dotnet run --project src/backend/HomeAutomation.Api -- --import-provider=ewelink --replace-revision=<revision>
   ```

Do this before the final export, so the NAS database has the new URIs. To do it later, run the same commands on Windows against a copy of the NAS database, or reconnect with the old URI from Windows. The second option is a rollback situation; see [rollback](#rollback-to-windows).

### 5. Stop Windows and check the grants

Cutover begins here. **Never run both installations at once.** They share OAuth grants (a refresh on one invalidates the other's refresh token), the eWeLink request budget and the ONECTA limit of 200 requests per day.

1. Stop the Windows backend (Ctrl+C in its terminal, or your restart script's stop step) and the Vite server.
2. The export script runs both 0088 dry runs and stops unless each reports **0** grants in the previous format. If one does not, stop here: run `--reencrypt-provider-grants=<provider>` with the API stopped, then repeat the dry run. Do not weaken this check.

### 6. Export the database

```powershell
.\deploy\synology\export-database.ps1 -Database <Windows schema name>
```

It asks for the migration account password without echoing it, refuses to run while something listens on port 5080, and writes `artifacts/synology/db/<schema>-windows-export-<time>.sql.gz` with a `.sha256` file. Before the export, note the ledger for comparison (read-only; no secrets):

```sql
SELECT COUNT(*), MAX(name) FROM schema_migrations;
```

### 7. Copy the vault keys

Copy **every** `*.key` file from the Windows `ConfigurationVault:KeyDirectory`, not only the active one: older key IDs still open values that were never rotated. Do not copy `Daikin:TokenKey` or the Data Protection key ring; the NAS needs neither.

```powershell
scp -O <Windows key directory>\*.key "${nas}:/tmp/"
ssh $nas "sudo mv /tmp/*.key $base/vault-keys/ && sudo chown -R 1654:1654 $base/vault-keys && sudo chmod 500 $base/vault-keys && sudo chmod 400 $base/vault-keys/*.key && ls -ln $base/vault-keys"
```

Each file must be exactly 32 bytes.

### 8. Restore the database

Copy the export and its checksum to `${HA_BASE}/backups/`, then over SSH:

```sh
cd /volume1/docker/homeautomation
sha256sum -c backups/<file>.sql.gz.sha256
sudo docker compose up -d db                 # first start: creates the schema and the three accounts
sudo docker inspect --format '{{.State.Health.Status}}' homeautomation-db     # wait for "healthy"

# The new schema must be empty (0):
sudo docker exec homeautomation-db bash -c 'mysql --defaults-extra-file=<(printf "[client]\nuser=root\npassword=%s\n" "$MYSQL_ROOT_PASSWORD") -N -e "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=DATABASE()" "$MYSQL_DATABASE"'

# Restore. The root password stays inside the container:
gunzip -c backups/<file>.sql.gz | sudo docker exec -i homeautomation-db bash -c 'exec mysql --defaults-extra-file=<(printf "[client]\nuser=root\npassword=%s\n" "$MYSQL_ROOT_PASSWORD") "$MYSQL_DATABASE"'

# Same ledger as on Windows:
sudo docker exec homeautomation-db bash -c 'mysql --defaults-extra-file=<(printf "[client]\nuser=root\npassword=%s\n" "$MYSQL_ROOT_PASSWORD") -e "SELECT COUNT(*), MAX(name) FROM schema_migrations" "$MYSQL_DATABASE"'
```

If Container Manager's `docker compose` is not available, use `sudo docker-compose` with the same arguments.

### 9. Run the migration as a no-op

```sh
sudo docker compose run --rm migrate
```

It applies nothing on an up-to-date dump. It verifies every recorded SHA-256 checksum against the scripts in the image and stops with `Checksum mismatch for migration …` if any differs. It does not create a viewer (`--bootstrap-user` is not in the command).

### 10. Create the Container Manager project

Container Manager → Project → Create:

- Name `homeautomation`, path `/docker/homeautomation` (the `HA_BASE` folder), source **Use existing docker-compose.yml** (`compose.yaml`).
- Do not enable Web Station portal settings.
- Start it. Container Manager runs `db`, then `migrate`, then `app`.

Container Manager reads `.env` from the project folder. If the editor reports a missing variable, start the project once over SSH with `sudo docker compose up -d` instead; the project still shows up in Container Manager.

### 11. Verify

```sh
sudo docker ps --format '{{.Names}} {{.Status}}'          # db and app healthy, migrate exited (0)
sudo docker exec homeautomation-app bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/ready HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && head -n 1 <&3'
sudo docker logs homeautomation-app 2>&1 | grep '"EventId":6100'
```

- **Startup event 6100.** It must appear once per integration (growatt, daikin, ewelink, tuya) with `Source` `Vault` and `ValidationStatus` `Valid`. Any `Invalid` stops startup with a provider-specific reason.
- **Event 6120** confirms the trusted reverse proxy addresses.
- **In the browser** (over the VPN): sign in again, then check the following.
  - **Dashboard:** current values.
  - **Live Growatt:** both inverters online.
  - **Daikin:** cloud values and „Облак“, since local is off.
  - **eWeLink:** relays and the WebSocket.
  - **Smart Life:** sensors.
  - **History and Alerts.**
  - **Settings:** fields are editable, which proves HTTPS reaches the app.
- **Cookie:** in the browser developer tools, the `homeautomation.session` cookie should be `Secure`.

### 12. Backups

- **Daily dump.** DSM Control Panel → Task Scheduler → Create → Scheduled Task → User-defined script, user `root`, daily at night: `sh /volume1/docker/homeautomation/backup-mysql.sh`. It writes `backups/<schema>-<UTC time>.sql.gz` (mode 600) with the read-only `home_backup` account, keeps 14 days, and refuses incomplete dumps. The password never appears on a command line: it reaches `mysqldump` through an option file on a pipe inside the container.
- **Hyper Backup** of the `HA_BASE` folder, with client-side encryption, **excluding `vault-keys/`**. Exclude `mysql/` as well, because the dumps are consistent and the live files are not.
- **A separate encrypted copy of the vault keys**, for example in a password manager or on an encrypted USB key, never next to the database backups. Without the keys the stored provider secrets and grants cannot be opened; with the keys and a dump, they can.

## Routine updates

From the repository root on Windows, with the key loaded in ssh-agent:

```powershell
.\deploy\synology\deploy.ps1 -NasHost <nas> -SshUser hadeploy -DryRun     # shows every step and NAS script, connects nowhere
.\deploy\synology\deploy.ps1 -NasHost <nas> -SshUser hadeploy
```

The steps are build, preflight, upload (`scp -O`), checksum and `docker load`, a backup labelled `pre-<tag>`, migrate, `docker compose up -d`, wait for `/health/ready`, and pruning to the newest three images and archives. The running and previous tags are always kept. The previous tag is written to `.deploy-previous`.

- **Migration fails.** The app is stopped, `HA_VERSION` returns to the previous tag, and the script names the backup taken just before. Migrations are never rolled back automatically (MySQL DDL commits statement by statement). Fix and rerun, or restore that backup (below) and start the previous version.
- **Health check fails.** The previous image is started again without migrate and checked. The database keeps the new schema; the script names the backup in case the old version cannot work with it.

To rerun without building again, add `-SkipBuild`. It reuses `artifacts\synology\homeautomation-<tag>.tar.gz` of the current commit when that archive exists and its SHA-256 matches the `.sha256` file; otherwise it builds as usual. Add `-ImageTag <tag>` to reuse the archive of another commit, for example after a commit that changed only these scripts or the documentation; that archive must exist and match.

Every NAS step is a `/bin/sh` script sent on ssh's standard input with LF line endings only (`nas-remote.ps1`). Windows PowerShell 5.1 appends CRLF to text piped to a native command, so the scripts are written to ssh directly; the NAS shell rejects a carriage return with `$'\r': command not found`.

Other parameters: `-KeyPath`, `-SshPort`, `-HaBase`, `-HealthTimeoutSeconds`, `-KeepImages`, `-ImageArchive <existing archive>`, `-NoSudo`, and `-AllowDirty` for test images tagged `-dirty`.

### Restore a backup

With the app stopped (`sudo docker compose stop app`), restore into an empty schema. Drop and recreate it as root, then run the restore command from step 8 with the chosen backup file. Then set `HA_VERSION` to the version that wrote it and run `sudo docker compose up -d`.

## VPN access and HTTPS

The app port listens on `127.0.0.1:8080` on the NAS. A reverse proxy on the NAS terminates HTTPS. In both options below the proxy connects from the container network gateway, so `ReverseProxy__KnownProxies` is `172.30.80.1` (`HA_NETWORK_GATEWAY`).

| | Tailscale + `tailscale serve` (recommended) | DSM VPN Server + DSM reverse proxy |
| --- | --- | --- |
| Setup | Install Tailscale from Package Center, sign in, enable MagicDNS and HTTPS certificates in the tailnet admin console, then `sudo tailscale serve --bg --https=443 http://127.0.0.1:8080`. | VPN Server package (OpenVPN), then Login Portal → Advanced → Reverse Proxy: HTTPS `<name>`:443 → HTTP 127.0.0.1:8080, Custom Header → **WebSocket** (needed by SignalR), and a certificate for that name. |
| Certificate | Automatic, trusted Let's Encrypt certificate for `<nas>.<tailnet>.ts.net`. | Self-managed. Let's Encrypt in DSM needs a public name and port 80, so in practice an internal CA must be installed on every client. |
| Open ports | None. | VPN Server needs a forwarded UDP/TCP port on the router, which breaks the no-open-ports rule. |
| Clients | Tailscale app on every phone and laptop. | OpenVPN profile on every client. |
| Dependencies | Tailscale's coordination service. The `ts.net` name appears in public certificate transparency logs. A DSM update can require re-enabling the package. | Everything stays on the NAS. |
| Headers | Sets `X-Forwarded-Proto: https`, `X-Forwarded-For` and keeps the original host. | Check that `X-Forwarded-Proto` reaches the app. If not, add it as a custom header with the value `$scheme`. |

`.env` for Tailscale:

```text
HA_PUBLIC_HOST=<nas>.<tailnet>.ts.net
ReverseProxy__Enabled=true
ReverseProxy__KnownProxies=172.30.80.1
ReverseProxy__PublicOrigin=https://<nas>.<tailnet>.ts.net
```

### Reverse proxy settings

| Setting | Meaning |
| --- | --- |
| `ReverseProxy:Enabled` | Default `false`: forwarded headers are ignored, exactly as before. |
| `ReverseProxy:KnownProxies` | IP addresses, comma-separated. Only these peers may set `X-Forwarded-Proto` and `X-Forwarded-For` (one hop). |
| `ReverseProxy:KnownNetworks` | CIDR networks, comma-separated. `/0` is refused. |
| `ReverseProxy:PublicOrigin` | Optional `https://host[:port]`. It also accepts `X-Forwarded-Host`, and only with that host. Without it the original `Host` header is used. |

If the proxy is enabled without any known proxy or network, or a value is invalid, startup stops with a clear message. The Development-only rule for `ha-dev.britishlab.org:5443` from loopback is separate and unchanged. Host filtering runs before forwarded headers, so `HA_PUBLIC_HOST` must be the name in the browser's address bar. HTTPS behind the proxy makes the session and antiforgery cookies `Secure`, enables Settings edits and lets the OAuth flows match their HTTPS callbacks.

## Rollback to Windows

1. Stop the NAS app: `sudo docker compose stop app`, or stop the project in Container Manager. Never run both.
2. Choose how to bring the data back.
   - **Recommended:** dump the NAS database with `backup-mysql.sh`, copy it to Windows and restore it into the Windows schema. Windows then has the current grants and the telemetry recorded on the NAS.
   - **Otherwise:** the Windows database is as old as the export. Any OAuth refresh on the NAS has replaced the refresh tokens, so Daikin and eWeLink on Windows may need **Reconnect**. If the redirect URIs were changed, see step 4. Telemetry from the NAS period is missing on Windows.
3. Start the Windows backend as before.

## Later: DaikinLocal over a VPN to Sturgel

The two local Daikin units answer only on the Sturgel LAN, in the 192.168.0.0/24 subnet. Enabling the source on the NAS would need a route from the NAS container to that subnet, for example a Tailscale subnet router in Sturgel. If the Sofia LAN also uses 192.168.0.0/24, the two subnets overlap and a plain route cannot tell them apart. The options are renumbering one LAN, a NAT or 4via6 mapping on the subnet router, or a local agent in Sturgel. This is not solved here. Until then, keep `DaikinLocal__Enabled=false`; ONECTA remains the source.
