# Поправка на deploy.ps1: командите към NAS-а се пращат с CRLF

Date: 2026-12-19

## Original prompt

Задача: Поправка на deploy.ps1 – командите към NAS-а се пращат с CRLF и падат с „$'\r': command not found“

СИМПТОМ
deploy/synology/deploy.ps1 build-на образа homeautomation:9222ddb9b5 успешно, но стъпката 'preflight' на NAS-а падна:
  sh: line 34: $'\r': command not found
  Step 'preflight' failed on the NAS (exit 127).
Причина: shell скриптовете, които deploy.ps1 праща по SSH (вградени here-string-ове), са с CRLF, защото .ps1 файлът е с CRLF (нужно за Windows PowerShell 5.1). /bin/sh на Synology не приема \r.

ПОПРАВКА
- Там, където deploy.ps1 (и евентуално build-image.ps1 или общ helper) праща скрипт към NAS-а (ssh … sh -s или подобно), премахни всички \r от текста точно преди изпращане (например -replace "`r", ""). Направи го на едно място (обща функция за всички стъпки: preflight, upload/load, backup, migrate, up, health, rollback, cleanup), а не поотделно.
- Провери дали и файловете, които се копират на NAS-а и се пускат там (backup-mysql.sh, .env шаблони и т.н.), са с LF. Добави .gitattributes правила: *.sh и файловете за NAS-а с eol=lf, а *.ps1 с eol=crlf (запази изискването за utf-8-sig и CRLF за .ps1).
- Добави параметър -SkipBuild (или -ImageTag), който ползва вече build-натия artifacts\synology\homeautomation-<tag>.tar.gz, ако съществува и SHA-256 съвпада, за да не се build-ва наново при повторно пускане.
- Провери и останалите стъпки за същия проблем (те не са стигнати досега).

ТЕСТОВЕ
- Тест (Pester или скрипт), че текстът, който се праща към NAS-а за всяка стъпка, не съдържа \r.
- -DryRun показва стъпките както досега.
- НЕ пускай реален deploy към NAS-а.

COMMIT
- Ако всичко минава: commit веднага, без да питаш („deploy: strip CR from remote scripts; LF for NAS files; -SkipBuild“). Без push.
- Запиши промпта и резултата по правилото от CLAUDE.md.
- Накрая: какво е сменено и точната команда за повторно пускане с -SkipBuild.

## Execution summary

Done on 2026-12-19 with Claude Code. The root cause was that Windows PowerShell 5.1 appends CRLF to a string piped to a native command, which left a final line holding only `\r`. The fix is `deploy/synology/nas-remote.ps1`: `New-NasScript` strips every CR, and `Invoke-NasProcess` writes the LF-only bytes straight to ssh's standard input. All steps of `deploy.ps1` go through it. `-SkipBuild [-ImageTag]` reuses an archive whose SHA-256 matches. `.gitattributes` now sets LF for NAS files and CRLF for `*.ps1`. Covered by `tests/synology-deploy.tests.ps1`. See [the result](../../prompt-results/0091-deploy-strip-cr-skipbuild-result.md).
