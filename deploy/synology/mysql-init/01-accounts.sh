#!/bin/sh
# Runs once, when ${HA_BASE}/mysql is empty (the first start of a new NAS installation), before the dump is restored.
# The MySQL image has already created the schema and the migration account (MYSQL_DATABASE, MYSQL_USER).
# This narrows the migration account and adds the runtime and backup accounts. Passwords come from the container
# environment and never appear on a command line.
(
  set -eu
  check_name() {
    case "$2" in
      *[!a-zA-Z0-9_]*|'') echo "$1: use only letters, digits and underscores." >&2; exit 1 ;;
    esac
  }
  check_password() {
    case "$2" in
      *[!a-zA-Z0-9_-]*|'') echo "$1: use only letters, digits, underscores and hyphens." >&2; exit 1 ;;
    esac
    if [ "${#2}" -lt 16 ]; then echo "$1 must be at least 16 characters." >&2; exit 1; fi
  }
  check_name MYSQL_DATABASE "$MYSQL_DATABASE"
  check_name MYSQL_USER "$MYSQL_USER"
  check_name HA_DB_RUNTIME_USER "$HA_DB_RUNTIME_USER"
  check_name HA_DB_BACKUP_USER "$HA_DB_BACKUP_USER"
  check_password HA_DB_RUNTIME_PASSWORD "$HA_DB_RUNTIME_PASSWORD"
  check_password HA_DB_BACKUP_PASSWORD "$HA_DB_BACKUP_PASSWORD"

  MYSQL_PWD="$MYSQL_ROOT_PASSWORD" mysql --protocol=socket --user=root <<SQL
REVOKE ALL PRIVILEGES ON \`$MYSQL_DATABASE\`.* FROM '$MYSQL_USER'@'%';
GRANT CREATE, ALTER, INDEX, REFERENCES, SELECT, INSERT, UPDATE ON \`$MYSQL_DATABASE\`.* TO '$MYSQL_USER'@'%';

CREATE USER IF NOT EXISTS '$HA_DB_RUNTIME_USER'@'%' IDENTIFIED BY '$HA_DB_RUNTIME_PASSWORD';
GRANT SELECT, INSERT, UPDATE, DELETE ON \`$MYSQL_DATABASE\`.* TO '$HA_DB_RUNTIME_USER'@'%';

CREATE USER IF NOT EXISTS '$HA_DB_BACKUP_USER'@'localhost' IDENTIFIED BY '$HA_DB_BACKUP_PASSWORD';
GRANT SELECT, SHOW VIEW, TRIGGER, LOCK TABLES ON \`$MYSQL_DATABASE\`.* TO '$HA_DB_BACKUP_USER'@'localhost';
GRANT SHOW_ROUTINE ON *.* TO '$HA_DB_BACKUP_USER'@'localhost';
SQL
)
