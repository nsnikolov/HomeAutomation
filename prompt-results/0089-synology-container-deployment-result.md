# Пакетиране за Synology DS225+ (Container Manager), достъп през VPN, пренасяне на базата и ключовете — резултат

- **Дата и час:** 2026-12-12 11:06 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit (`Synology container deployment: compose, scripts, reverse proxy option (prompt 0089)`)
- **Статус:** завършено като подготовка. Двете проверки с Docker (build на образа и `docker compose config`) не са пускани, защото на тази машина няма Docker.

## Какво е направено

**1. Reverse proxy в backend-а**

- **Настройки:** нов клас `ReverseProxySettings` (`src/backend/HomeAutomation.Api/ReverseProxySettings.cs`).
  - `ReverseProxy:Enabled` (по подразбиране false).
  - `ReverseProxy:KnownProxies` (IP адреси) и `ReverseProxy:KnownNetworks` (CIDR), разделени със запетая или като масив.
  - По желание `ReverseProxy:PublicOrigin`.
- **Поведение при включено:** `X-Forwarded-Proto` и `X-Forwarded-For` се приемат само от тези адреси, през един hop.
  - `X-Forwarded-Host` се приема само ако има `PublicOrigin`, и то само с неговия хост.
- **Грешна конфигурация спира startup-а:** включено без доверен адрес, мрежа `/0` или origin без https.
- **Лог:** event 6120 при старт.
- **Без промяна:** правилото за `ha-dev.britishlab.org:5443` в Development е същото.
- **Свързани ефекти:** зад proxy-то бисквитките за сесия и antiforgery стават `Secure`, редакцията в Settings работи (`IsHttps`), а OAuth проверките за HTTPS и origin минават.
- **Тестове:** `ReverseProxyTests`, 15 теста през истинския pipeline.
  - Доверен адрес и доверена мрежа → https и Secure бисквитка.
  - Недоверен адрес и loopback → заглавката се пренебрегва.
  - Изключено → както досега.
  - `PublicOrigin` приема само собствения си хост.
  - Опасни настройки → грешка при старт.

**2. Файлове за NAS-а (`deploy/synology/`)**

- **`compose.synology.yaml`:**
  - Образ `homeautomation:${HA_VERSION}`, без build.
  - `db` (mysql:8.4, без публикуван порт), `migrate` (само `--migrate`, без bootstrap), `app`.
  - Bind mounts под `${HA_BASE}`: `mysql/`, `dataprotection/` (rw), `vault-keys/` (ro).
  - `TZ=Europe/Sofia`, simulator off, `DaikinLocal__Enabled=false`, четирите провайдъра с `Source=Vault`.
  - Healthchecks (aspnet образът няма curl, затова проверката е през bash `/dev/tcp`), `restart: unless-stopped`.
  - Портът е на `${HA_APP_ADDRESS:-127.0.0.1}:${HA_APP_PORT:-8080}`.
  - Фиксирана мрежа 172.30.80.0/24, за да се знае адресът на proxy-то (gateway 172.30.80.1).
- **`.env.synology.example`:** само имена, без стойности за тайните.
  - Паролите за базата са `HA_DB_*`. Compose ги превръща в `Database__*` за всяка услуга, защото migrate и app ползват различни акаунти.
  - Пътищата `ConfigurationVault__KeyDirectory` и `DataProtection__KeyDirectory` са фиксирани в compose.
- **`mysql-init/01-accounts.sh`:** пуска се само върху празна папка с данни.
  - Стеснява migration акаунта до `CREATE, ALTER, INDEX, REFERENCES, SELECT, INSERT, UPDATE`.
  - Създава runtime акаунт (`SELECT, INSERT, UPDATE, DELETE`, както в съществуващия compose) и read-only акаунт за backup.
- **`build-image.ps1`:**
  - Прави `docker build --platform linux/amd64` с таг = git short hash. Ако има непубликувани промени в следени файлове, иска `-AllowDirty` и тагът става `-dirty`.
  - Записва `docker save` + gzip в `artifacts/synology/` заедно с `.sha256`.
  - Ако няма Docker, спира с ясна грешка. Има `-DryRun`.
- **`export-database.ps1`:**
  - Първо пуска двата dry run-а от 0088 и спира, ако някой не върне 0 стари токена.
  - Отказва да работи, докато backend-ът слуша на 5080.
  - Пуска `mysqldump --single-transaction --routines --triggers --set-gtid-purged=OFF --hex-blob --no-tablespaces` с migration акаунта.
  - Паролата се въвежда скрито и минава през временен option файл, достъпен само за текущия потребител. Файлът се трие след dump-а.
  - Резултатът е `artifacts/synology/db/<схема>-windows-export-<време>.sql.gz` + `.sha256`. Dump-ът няма `CREATE DATABASE`/`USE`, така че се възстановява в схема с всякакво име.
- **`deploy.ps1`:**
  - Стъпки: build → preflight → `scp -O` → `sha256sum -c` + `docker load` → `backup-mysql.sh` → `HA_VERSION` в `.env` (предишният таг се пази в `.deploy-previous`) → `compose run --rm migrate` → `compose up -d` → `/health/ready` с таймаут → prune (3 тага; текущият и предишният остават винаги).
  - **Неуспешен migrate:** спира app, връща предишния таг в `.env` и казва кой backup да се ползва. Миграциите не се връщат автоматично.
  - **Неуспешен health:** пуска предишния образ без migrate и го проверява.
  - **SSH:** ключ (`~/.ssh/synology_deploy` или ssh-agent), `sudo -n` или `-NoSudo`. Пароли няма никъде.
  - **`-DryRun`:** показва всички стъпки и скриптове за NAS-а, без мрежа.
- **`backup-mysql.sh`:** за DSM Task Scheduler.
  - Пуска `docker exec` + `mysqldump` с read-only акаунта и записва gzip в `backups/` с права 600. Пази 14 дни.
  - Отказва непълен dump.
  - Паролата е само в средата на контейнера и стига до mysqldump през option файл на pipe, не през командния ред.
- **`.gitignore`:** игнорира `artifacts/` и `.env*` с изключение на примерите.

**3. Документация**

- **[docs/deployment/synology.md](../docs/deployment/synology.md)** описва:
  - SSH: отделен DSM потребител, права, ключ, достъп до Docker (препоръка: ограничен sudo) и какво губят DSM ъпдейтите.
  - Папки, UID/GID и права.
  - Първото пренасяне по стъпки и рутинните ъпдейти.
  - Tailscale + `tailscale serve` срещу DSM reverse proxy (препоръка: Tailscale, без отворени портове).
  - Откъде идват redirect URI-тата и как се сменят.
  - Превключването, rollback-а и по-късното включване на DaikinLocal с бележката за подмрежата 192.168.0.0/24.
- **Връзки** от README, `07-security-deployment.md` и AI_HANDOFF.

**Проверено, че не трябва нищо legacy.** С `Source=Vault` за четирите провайдъра и конвертирани токени startup-ът не чете `Daikin:*`, `Ewelink:*`, `Tuya:*` и `Growatt:*`, нито `Daikin:TokenKey`, нито стария Data Protection ring. Data Protection вече държи само бисквитките за вход и antiforgery. Token refresh не праща redirect URI, така че съществуващите връзки работят и без смяната му.

## Проверки

- **Backend:** Release build без предупреждения; 365 + 97 теста минаха, от тях 15 нови.
- **Frontend:** Vitest 294 минаха; build мина. Предупреждението за размера на chunk-а е отпреди.
- **PowerShell:** трите скрипта се парсват без грешки.
- **sh -n:** мина за `backup-mysql.sh`, `01-accounts.sh` и седемте скрипта за NAS-а, които генерира `deploy.ps1 -DryRun -NasHost 192.0.2.10`.
- **Симулация:** migrate и prune са пуснати срещу фалшив `docker`.
  - Смяната на версията работи.
  - При неуспешен migrate предишният таг се връща.
  - Prune пази текущия и предишния таг.
- **Не е пускано:** build на образа и `docker compose config`, защото на машината няма Docker. Нищо не е пипало NAS-а, живата база или работещия backend.

## Променени файлове

- Нови: `deploy/synology/compose.synology.yaml`, `deploy/synology/.env.synology.example`, `deploy/synology/mysql-init/01-accounts.sh`, `deploy/synology/build-image.ps1`, `deploy/synology/export-database.ps1`, `deploy/synology/deploy.ps1`, `deploy/synology/backup-mysql.sh`, `src/backend/HomeAutomation.Api/ReverseProxySettings.cs`, `tests/HomeAutomation.IntegrationTests/ReverseProxyTests.cs`, `docs/deployment/synology.md`, `docs/prompts/0089-synology-container-deployment.md`, този файл.
- Променени: `src/backend/HomeAutomation.Api/Program.cs`, `.gitignore`, `.gitattributes` (LF за compose и .env примера), `README.md`, `docs/AI_HANDOFF.md`, `docs/architecture/07-security-deployment.md`, `docs/prompts/README.md`.

## Отворено

- **Docker:** първият build на образа е и първата реална проба. Трябва Docker Desktop.
- **Заглавките от proxy-то:** при `tailscale serve` да се провери на живо, че `X-Forwarded-Proto` стига до app-а. Признаци: Settings се редактира, а бисквитката `homeautomation.session` е `Secure`.
- **`.env` в Container Manager:** ако Container Manager не прочете `.env` от папката на проекта, първият старт е през SSH (`sudo docker compose up -d`).
- **Redirect URI-тата:** сменят се само ако ще има нов OAuth consent. Начинът е в ръководството, стъпка 4.
- **DaikinLocal на NAS-а:** не е решено (VPN до Стъргел, подмрежата 192.168.0.0/24).

## Стъпки за ръчно изпълнение (по ред)

Пълното описание е в [ръководството](../docs/deployment/synology.md#first-transfer).

1. **Windows, подготовка:** инсталирай Docker Desktop. Провери `ssh -V` (Windows OpenSSH 9.x).
2. **NAS, SSH:**
   - Създай DSM потребител `hadeploy` в administrators. Забрани му приложенията.
   - Включи SSH и user home.
   - На Windows направи `ssh-keygen -t ed25519 -f $HOME\.ssh\synology_deploy` и `ssh-add`.
   - Качи публичния ключ. Провери правата: home 755, `.ssh` 700, `authorized_keys` 600.
   - Направи `/etc/sudoers.d/hadeploy` с NOPASSWD само за `/usr/local/bin/docker` и `/usr/local/bin/docker-compose`.
3. **NAS, папки:** създай ги с командите от раздел „Folders and owners“: `mysql` 999:999, `dataprotection` 1654:1654, `vault-keys`, `backups`, `images`, `mysql-init`.
4. **Windows → NAS, файлове:** копирай с `scp -O`:
   - `compose.synology.yaml` като `compose.yaml`;
   - `backup-mysql.sh`;
   - `mysql-init/01-accounts.sh`;
   - `.env.synology.example` като `.env` (права 600).
5. **NAS, `.env`:** попълни паролите (`openssl rand -hex 24`, нови, не тези от Windows), `HA_DB_NAME`, `ConfigurationVault__ActiveKeyId`, Growatt `PropertyId`, `HA_PUBLIC_HOST` и `ReverseProxy__*`. За Tailscale: `Enabled=true`, `KnownProxies=172.30.80.1`, `PublicOrigin=https://<nas>.<tailnet>.ts.net`.
6. **NAS, Tailscale:** инсталирай пакета, включи MagicDNS и HTTPS, после `sudo tailscale serve --bg --https=443 http://127.0.0.1:8080`.
7. **Windows, образ:** `.\deploy\synology\build-image.ps1`, после `scp -O` на `.tar.gz` и `.sha256` в `images/`.
   - На NAS-а: `sha256sum -c`, после `gunzip -c … | sudo docker load` (или Container Manager → Image → Add from file).
   - Сложи `HA_VERSION=<таг>` в `.env`.
8. **По желание, redirect URI-тата:**
   - Регистрирай `https://<host>/api/v1/daikin/callback` и `…/api/v1/ewelink/callback` в порталите.
   - Смени `Daikin:RedirectUri` и `Ewelink:RedirectUri` в User Secrets.
   - Пусни `--import-provider=daikin --dry-run`, после `--replace-revision=N`. Същото за ewelink.
9. **Превключване:** спри Windows backend-а и Vite. От тук нататък никога не пускай двете инсталации едновременно.
10. **Windows, export:** `.\deploy\synology\export-database.ps1 -Database <схема>`. Той проверява 0 стари токена и пита за паролата скрито. Копирай `.sql.gz` и `.sha256` в `${HA_BASE}/backups/`.
11. **Windows → NAS, ключове:** копирай всички `*.key` от Windows папката на хранилището във `vault-keys/`. Права: собственик 1654:1654, папка 500, файлове 400. Не копирай `Daikin:TokenKey` и Data Protection ring-а.
12. **NAS, възстановяване:**
    - `sudo docker compose up -d db` и изчакай healthy.
    - Провери, че схемата е празна, и възстанови с командата от стъпка 8 в ръководството.
    - Провери `schema_migrations` (броят и последното име да са като на Windows).
    - Пусни `sudo docker compose run --rm migrate`. Не трябва да приложи нищо и проверява checksum-ите.
13. **Container Manager:** Project → Create, папка `/docker/homeautomation`, съществуващ `compose.yaml`, после Start.
14. **Проверка:**
    - `db` и `app` са healthy, `/health/ready` връща 200.
    - Event 6100 показва `Vault`/`Valid` за четирите провайдъра.
    - Влез пак в браузъра. Провери страниците, дали Settings се редактира и дали бисквитката е `Secure`.
    - Абонирай телефона за push от новия адрес.
15. **Backups:**
    - Task Scheduler (root, всяка нощ): `sh /volume1/docker/homeautomation/backup-mysql.sh`.
    - Hyper Backup на `HA_BASE` с криптиране, без `vault-keys/` и `mysql/`.
    - Отделно криптирано копие на ключовете.
16. **Следващи ъпдейти:** `.\deploy\synology\deploy.ps1 -NasHost <nas> -SshUser hadeploy -DryRun`, после същото без `-DryRun`.

**Вход:** NAS-ът започва с нов, празен Data Protection ring. Всички влизат веднъж наново със същите акаунти и пароли, защото те идват с базата. Настройките в localStorage и push абонаментите са за всеки адрес поотделно.

**Връщане към Windows:**

1. Спри app-а на NAS-а.
2. Препоръчително: направи dump на NAS базата с `backup-mysql.sh` и го възстанови в схемата на Windows.
3. Пусни Windows backend-а.

Ако пуснеш Windows със старата база, токените може вече да са освежени на NAS-а. Тогава Daikin и eWeLink искат Reconnect, а телеметрията от периода на NAS-а липсва.
