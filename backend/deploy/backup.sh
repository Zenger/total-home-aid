#!/usr/bin/env bash
# Nightly Postgres dump, kept for 14 days. Installed as a cron job by provision.sh.
# Restore:  gunzip -c <file> | docker compose exec -T db psql -U "$POSTGRES_USER" "$POSTGRES_DB"
set -euo pipefail
umask 077 # dumps contain password hashes
cd "$(dirname "$0")/.."   # backend/
set -a; . ./.env; set +a

DIR=/var/backups/totalhomeaid
FILE="$DIR/db-$(date -u +%Y%m%dT%H%M%SZ).sql.gz"
docker compose exec -T db pg_dump -U "$POSTGRES_USER" --clean --if-exists "$POSTGRES_DB" | gzip > "$FILE"
find "$DIR" -name 'db-*.sql.gz' -mtime +14 -delete
echo "$(date -u +%FT%TZ) backup ok: $FILE ($(du -h "$FILE" | cut -f1))"
