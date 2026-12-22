#!/usr/bin/env bash
# Проверка поиска для досье (#189): пускают ли Яндекс и Bing с адреса этой машины. Временный контейнер без открытых портов,
# шесть запросов с паузами, после проверки удаляется. Запуск на сервере: bash server/searxng/check.sh
set -euo pipefail
cd "$(dirname "$0")"
name=hh-searxng-check
image=${SEARXNG_IMAGE:-searxng/searxng@sha256:56b2e6d3c3d1ba7dc91d85404a84fadf9138e7ccb88bdd55571f2840390354e6}
trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT
chmod a+r settings.yml check.py
docker run -d --name "$name" --memory 512m --cpus 1 -e GRANIAN_HOST=0.0.0.0 -e SEARXNG_SECRET="$(head -c 32 /dev/urandom | sha256sum | cut -c1-64)" \
  -v "$PWD/settings.yml:/etc/searxng/settings.yml:ro" -v "$PWD/check.py:/tmp/check.py:ro" "$image" >/dev/null
sleep 20
docker exec "$name" /usr/local/searxng/.venv/bin/python /tmp/check.py
echo '--- лог'
docker logs "$name" 2>&1 | grep -iE 'captcha|denied|too many|error' | cut -c1-250 | tail -15 || true
