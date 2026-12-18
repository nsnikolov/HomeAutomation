# Поправка на deploy.ps1: CR в скриптовете към NAS-а, LF за файловете на NAS-а, -SkipBuild — резултат

- **Дата и час:** 2026-12-19 00:22 (Europe/Sofia)
- **Инструмент:** Claude Code
- **Commit:** този commit („deploy: strip CR from remote scripts; LF for NAS files; -SkipBuild“)
- **Статус:** завършено

## Истинската причина

`Invoke-Remote` вече заменяше CRLF с LF, а скриптът свършваше с ред `#`, който трябваше да „поеме“ CR. Но Windows PowerShell 5.1 добавя `\r\n` **след** края на string-а, когато го подава на native програма (`$script | ssh …`). Затова последният ред беше само `\r`. Проверено с `od -c`: `… # \n \r \n`. Това е точно ред 34 от грешката. Самите проверки в preflight са минали. На NAS-а не е променено нищо освен `mkdir -p images`.

## Какво е сменено

- **`deploy/synology/nas-remote.ps1` (нов, общ за всички стъпки):**
  - `New-NasScript` сглобява prelude + стъпката и маха всеки `\r`.
  - `Invoke-NasProcess` пуска ssh чрез `System.Diagnostics.Process` и записва байтовете (UTF-8 без BOM, само LF) директно в stdin на ssh, без pipeline-а на PowerShell. Връща exit code и редовете от stdout, а stderr отива в конзолата.
  - `ConvertTo-NativeArgument` слага кавички на аргументите по правилата на Windows (например път до ключ с интервали).
  - `Test-ImageArchive` проверява archive-а срещу `.sha256`.
- **`deploy.ps1`:** `Invoke-Remote` вече ползва само тези функции. Така всички стъпки (preflight, load, backup, migrate, app/health, rollback, prune) минават през едно място. Upload е `scp` на файлове, а не на скрипт.
  - Нови параметри `-SkipBuild` и `-ImageTag <tag>`. `-SkipBuild` преизползва `artifacts\synology\homeautomation-<tag>.tar.gz` на текущия commit, ако съществува и SHA-256 съвпада. Иначе build-ва както досега.
  - С `-ImageTag` се взема archive-ът на друг commit. Той трябва да съществува и да съвпада, иначе скриптът спира преди preflight.
  - `-ImageArchive` вече също проверява SHA-256.
  - `-DryRun` показва стъпките както преди: изходът е идентичен байт по байт.
- **`.gitattributes`:**
  - `deploy/synology/mysql-init/**` и `deploy/synology/*.env*` са с `eol=lf`. Вече имаше правила за `*.sh` и `deploy/synology/*.yaml`.
  - `*.ps1` и `*.psm1` са с `eol=crlf`.
  - В индекса всичко вече беше с LF, затова не трябваше renormalize. Файловете, които се копират на NAS-а (`backup-mysql.sh`, `mysql-init/01-accounts.sh`, compose, `.env.synology.example`), са с LF и в индекса, и в работната папка.
  - Скриптовете `.ps1` в `deploy/synology` са ASCII, затова не им трябва BOM. Правилото „UTF-8 с BOM, ако има други символи“ е записано в коментар.
- **`tests/synology-deploy.tests.ps1` (нов, за Windows PowerShell 5.1):**
  - Скриптът на всяка от седемте стъпки е без `\r` и без BOM, пълен е и минава `sh -n` (с `sh.exe` от Git).
  - Точните байтове, които стигат до stdin на фалшив ssh, са без CR. Аргументи с кавички и интервали пристигат цели, а exit code-ът и изходът се връщат.
  - `Test-ImageArchive` работи правилно при липсващ, съвпадащ и променен archive.
  - `-SkipBuild -ImageTag` преизползва валиден archive, а липсващ спира run-а преди preflight. `-ImageTag` без `-SkipBuild` се отказва.
  - Dry run показва всички стъпки.
- **`docs/deployment/synology.md`:** нов ред за `nas-remote.ps1` в таблицата, описание на `-SkipBuild`/`-ImageTag` и защо се праща само LF.
- `docs/AI_HANDOFF.md`, `docs/prompts/0091-deploy-strip-cr-skipbuild.md`, `docs/prompts/README.md`.

## Проверка

- `powershell -NoProfile -File tests/synology-deploy.tests.ps1` извежда „synology-deploy tests passed.“
- Dry run преди и след промяната: изходът е идентичен. Скриптовете се различават само по празния ред след prelude-а и махнатия ред `#`.
- `artifacts\synology\homeautomation-9222ddb9b5.tar.gz` минава проверката на SHA-256. Dry run с `-SkipBuild -ImageTag 9222ddb9b5` го ползва, без да build-ва.
- Реален deploy към NAS-а не е пускан. Не е ползван Docker и не е имало мрежова връзка.

## Повторно пускане

Image-ът съдържа само `src/` и `database/`, а този commit не ги пипа. Затова вече build-натият `9222ddb9b5` е същият като нов build. Новият commit има друг hash, затова използвай `-ImageTag`:

```powershell
.\deploy\synology\deploy.ps1 -NasHost synology-lidice.tail371188.ts.net -SshUser hadeploy -SkipBuild -ImageTag 9222ddb9b5
```

Ако SSH потребителят ти не е `hadeploy`, смени `-SshUser`. За преглед без връзка добави `-DryRun`.

## Отворено

- Пренасянето през `Process` е проверено с фалшив ssh, не с истинския NAS. Първият реален deploy ще го потвърди.
