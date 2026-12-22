#!/usr/bin/env bash
# Проверка, что бэкап восстанавливается (#183): дамп разворачивается в одноразовый Postgres без сети и томов, боевая база
# не участвует. Запуск от root: restore-check.sh [файл.dump]; без файла — самый свежий дамп из BACKUP_DIR.
# Порядок восстановления боевой базы — docs/DEPLOY.md, «Как откатить»
set -euo pipefail

BACKUP_DIR="${BACKUP_DIR:-/var/backups/hh-autoapplier}"
# Та же мажорная версия, что у базы в docker-compose.yml
IMAGE="${IMAGE:-postgres:17-alpine}"

file=${1:-$(find "$BACKUP_DIR" -maxdepth 1 -type f -name '*.dump' -printf '%T@ %p\n' | sort -rn | head -n 1 | cut -d' ' -f2-)}
[[ -n "$file" && -s "$file" ]] || { echo "Дамп не найден: ${file:-$BACKUP_DIR}" >&2; exit 1; }
echo "Проверяется: $file ($(du -h "$file" | cut -f1), $(date -r "$file" '+%Y-%m-%d %H:%M'))"

container=$(docker run -d --network none --tmpfs /var/lib/postgresql/data -e POSTGRES_USER=hhapplier -e POSTGRES_DB=hhapplier \
  -e POSTGRES_HOST_AUTH_METHOD=trust "$IMAGE")
trap 'docker rm -f -v "$container" >/dev/null' EXIT

# По TCP: на время первичной настройки образ поднимает временный сервер, который слушает только сокет
ready=""
for _ in $(seq 1 60); do
  if docker exec "$container" pg_isready -q -h 127.0.0.1 -U hhapplier -d hhapplier; then ready=1; break; fi
  sleep 1
done
[[ -n "$ready" ]] || { echo "Временный Postgres не поднялся" >&2; exit 1; }

docker exec -i "$container" pg_restore -U hhapplier -d hhapplier --exit-on-error <"$file" \
  || { echo "Дамп НЕ восстанавливается" >&2; exit 1; }

query() { docker exec "$container" psql -U hhapplier -d hhapplier -Atc "$1"; }
users=$(query 'select count(*) from "AspNetUsers"')
echo "Последняя миграция: $(query 'select max("MigrationId") from "__EFMigrationsHistory"')"
echo "Пользователей: $users, вакансий: $(query 'select count(*) from "Vacancies"'), откликов: $(query 'select count(*) from "JobApplications"')"
[[ "$users" -gt 0 ]] || { echo "В дампе нет ни одного пользователя" >&2; exit 1; }
echo "Дамп восстанавливается"
