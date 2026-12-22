#!/usr/bin/env bash
# Настоящие досье о компаниях на модели этого сервера (#189): временный стенд рядом с боевым — своя пустая база, свой SearXNG.
# Запуск на сервере из копии репозитория: bash scripts/dossier-check.sh <каталог боевого server> <номер вакансии>...
# Из боевого .env берутся только LLM_* и прокси: бот, пуши и сбор на стенде не работают. Значения не печатаются.
# Только нужные подключения: CHECK_MODELS=gigachat-max bash scripts/dossier-check.sh …
# Расход: на компанию — три страницы hh.ru и три запроса к Яндексу на каждую модель. После проверки стенд удаляется целиком.
set -euo pipefail
prod=$(cd "$1" && pwd)
shift
cd "$(dirname "$0")/../server"
work=$(mktemp -d)
umask 077
grep -E '^(LLM_[A-Z_]+|HTTPS_PROXY|NO_PROXY)=' "$prod/.env" | grep -v '^LLM_PROVIDERS_FILE=' >"$work/env"
password=$(head -c 24 /dev/urandom | sha256sum | cut -c1-40)
cat >>"$work/env" <<ENV
LLM_PROVIDERS_FILE=$prod/llm-providers.env
COMPOSE_PROFILES=search
ORGANIZATION_SEARCH_WEB_URL=http://searxng:8080
SEARXNG_SECRET=$(head -c 32 /dev/urandom | sha256sum | cut -c1-64)
POSTGRES_PASSWORD=$password
ADMIN_EMAIL=check@dossier.test
ADMIN_PASSWORD=$password
ENV
# Порты стенда наружу и на хост не нужны; ограничения — чтобы не мешать боевому
cat >"$work/override.yml" <<'YML'
services:
  db:
    ports: !reset []
  api:
    ports: !reset []
    mem_limit: 1g
    environment:
      Collector__CollectOnStartup: "false"
      Collector__IntervalMinutes: "10080"
  searxng:
    mem_limit: 512m
YML
# Адрес прокси с логином и паролем попадает в тексты ошибок сети (#230)
hide() { sed -uE 's#://[^/@ ]+@#://***@#g'; }
stand() { docker compose -p hh-dossier-check --env-file "$work/env" -f docker-compose.yml -f "$work/override.yml" "$@"; }
trap 'stand down -v --rmi local >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
chmod a+r searxng/settings.yml
stand up -d --build --quiet-pull >"$work/build.log" 2>&1 || { tail -30 "$work/build.log"; exit 1; }
for _ in $(seq 60); do
  stand exec -T searxng /usr/local/searxng/.venv/bin/python -c 'import urllib.request as u; u.build_opener(u.ProxyHandler({})).open("http://api:8080/health", timeout=3)' >/dev/null 2>&1 && break
  sleep 2
done
stand exec -T -e CHECK_EMAIL=check@dossier.test -e CHECK_PASSWORD="$password" -e CHECK_MODELS="${CHECK_MODELS:-}" searxng /usr/local/searxng/.venv/bin/python - "$@" <../scripts/dossier-check.py | hide
echo '--- предупреждения API'
stand logs --no-log-prefix api 2>/dev/null | grep -iE 'warn|досье|поиск о компаниях|fail' -A1 | hide | cut -c1-300 | tail -20 || true
