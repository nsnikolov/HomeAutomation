#!/bin/sh
# Home Automation database backup on the Synology NAS.
#
# DSM: Control Panel -> Task Scheduler -> Create -> Scheduled Task -> User-defined script, user root, daily, e.g.:
#   sh /volume1/docker/homeautomation/backup-mysql.sh
# deploy.ps1 also runs it (through sudo) before every migration and reads the last line it prints.
#
# Runs mysqldump inside the db container with the read-only backup account. The password stays in the container
# environment and reaches mysqldump through an option file on a pipe, never on a command line.
# Writes ${HA_BASE}/backups/<schema>-<UTC timestamp>.sql.gz (mode 600) and keeps 14 days of scheduled backups.
#
# Options: HA_BASE (default /volume1/docker/homeautomation), HA_DB_CONTAINER (default homeautomation-db), HA_DOCKER,
#          HA_BACKUP_RETENTION_DAYS (default 14), HA_BACKUP_LABEL (added to the file name, e.g. pre-migrate).
set -eu

HA_BASE="${HA_BASE:-/volume1/docker/homeautomation}"
CONTAINER="${HA_DB_CONTAINER:-homeautomation-db}"
RETENTION="${HA_BACKUP_RETENTION_DAYS:-14}"
LABEL="${HA_BACKUP_LABEL:-}"
BACKUPS="$HA_BASE/backups"

case "$RETENTION" in *[!0-9]*|'') echo "HA_BACKUP_RETENTION_DAYS must be a number." >&2; exit 2 ;; esac
case "$LABEL" in *[!a-zA-Z0-9_-]*) echo "HA_BACKUP_LABEL: letters, digits, '_' and '-' only." >&2; exit 2 ;; esac

# HA_DOCKER lets deploy.ps1 pass "sudo -n /usr/local/bin/docker"; the scheduled root task finds docker itself.
DOCKER="${HA_DOCKER:-}"
if [ -z "$DOCKER" ]; then
  DOCKER="$(command -v docker || true)"
  [ -n "$DOCKER" ] || DOCKER=/usr/local/bin/docker
  [ -x "$DOCKER" ] || { echo "docker not found." >&2; exit 2; }
fi

umask 077
mkdir -p "$BACKUPS"
chmod 700 "$BACKUPS"

if [ "$($DOCKER inspect --format '{{.State.Running}}' "$CONTAINER" 2>/dev/null)" != "true" ]; then
  echo "Container $CONTAINER is not running." >&2
  exit 3
fi

SCHEMA="$($DOCKER exec "$CONTAINER" printenv MYSQL_DATABASE)"
case "$SCHEMA" in *[!a-zA-Z0-9_]*|'') echo "Unexpected schema name in $CONTAINER." >&2; exit 3 ;; esac

STAMP="$(date -u +%Y%m%d-%H%M%S)"
NAME="$SCHEMA-$STAMP${LABEL:+-$LABEL}.sql.gz"
TARGET="$BACKUPS/$NAME"
PARTIAL="$TARGET.partial"

# bash inside the container: printf is a builtin, so the password never shows up in a process list.
# shellcheck disable=SC2016
if ! $DOCKER exec "$CONTAINER" bash -c '
    exec mysqldump --defaults-extra-file=<(printf "[client]\nuser=%s\npassword=%s\n" "$HA_DB_BACKUP_USER" "$HA_DB_BACKUP_PASSWORD") \
      --protocol=socket --single-transaction --routines --triggers --set-gtid-purged=OFF --hex-blob --no-tablespaces \
      --default-character-set=utf8mb4 "$MYSQL_DATABASE"' | gzip -c > "$PARTIAL"; then
  rm -f "$PARTIAL"
  echo "mysqldump failed; no backup written." >&2
  exit 4
fi

# A complete dump ends with the "Dump completed" comment; refuse truncated output.
if ! gzip -dc "$PARTIAL" | tail -n 1 | grep -q 'Dump completed'; then
  rm -f "$PARTIAL"
  echo "The dump is incomplete; no backup written." >&2
  exit 4
fi
mv "$PARTIAL" "$TARGET"
chmod 600 "$TARGET"

# Retention: only this script's own files; the restore source and manual copies stay.
find "$BACKUPS" -maxdepth 1 -type f -name "$SCHEMA-????????-??????*.sql.gz" -mtime +"$RETENTION" -exec rm -f {} \;

echo "$TARGET"
