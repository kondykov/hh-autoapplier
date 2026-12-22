# Деплой backend на сервер

Деплой запускается только вручную: Actions → **Deploy** → **Run workflow**. Автоматического выката после push нет. На сервере работает self-hosted GitHub runner: он сам подключается к GitHub, входящие порты не нужны.

Workflow — [`.github/workflows/deploy.yml`](../.github/workflows/deploy.yml), логика — [`server/deploy/deploy.sh`](../server/deploy/deploy.sh).

## Как запустить

1. Actions → Deploy → Run workflow, «Use workflow from» — `master`.
2. В поле «Что выкатить» указать ветку, тег или SHA (по умолчанию `master`). Флажок «Бэкап БД» оставить включённым.
3. Итог смотреть в Summary запуска: что было, что стало, ответ `/health`, файл бэкапа.

Что делает скрипт:

- выбирает коммит: только из веток и тегов этого репозитория;
- проверяет CI именно этого коммита: нет прогона, идёт, красный — отказ, сервер не меняется;
- проверяет, что файлы из `COMPOSE_FILE` в `server/.env` есть в выкатываемом коммите, иначе отказ до бэкапа;
- делает `pg_dump` в `/var/backups/hh-autoapplier/hhapplier-deploy-<дата>-<коммит>.dump`;
- сохраняет логи API до выката в `/var/backups/hh-autoapplier/api-logs-<дата>-<коммит>.log.gz` (#184; хранятся 30 дней, `KEEP_API_LOGS_DAYS`);
- выполняет checkout в `/opt/hh-autoapplier`, `docker compose up -d --build` с `GIT_COMMIT` выкатываемого коммита (его показывает `GET /api/version`) и ждёт `/health` (до 3 минут); затем сверяет `commit` из `GET /api/version` с выкатываемым коммитом (#116): другой коммит — сбой и откат, 401 — сборка до #116, версия в Summary «нет»;
- при сбое сохраняет логи API в `/var/backups/hh-autoapplier/deploy-failed-*.log`, возвращает предыдущий коммит, задача становится красной. GitHub присылает письмо о сбое; уведомление в Telegram — после #28.

Образ собирается из корня репозитория (#130): сначала шаг Node (`node:22-alpine`, `npm ci` и `npm run build:web`) собирает веб, затем `dotnet publish`. Сборке нужен доступ к Docker Hub и registry.npmjs.org; `HTTPS_PROXY` из `server/.env` действует только на работающий контейнер, не на сборку. Сам `deploy.sh` не менялся: compose по-прежнему запускается из `server/`.

Одновременно идёт только один деплой. Логи Actions в публичном репозитории видны всем, поэтому логи приложения в них не выводятся.

## Как откатить

Запустить Deploy и в поле ref указать SHA нужной версии (видно в Summary прошлых запусков, поле «Было»). Откат идёт тем же путём и с той же проверкой CI.

Миграции при откате кода назад не отменяются. Если новая версия изменила схему и старая с ней не работает, восстановите базу из бэкапа, сделанного перед выкатом (от root на сервере):

```bash
cd /opt/hh-autoapplier/server
docker compose stop api
docker compose exec -T db pg_restore -U hhapplier -d hhapplier --clean --if-exists < /var/backups/hh-autoapplier/ФАЙЛ.dump
docker compose start api
```

Если задача красная с текстом «откат НЕ удался» или деплой был отменён посреди выката, сервер остаётся в промежуточном состоянии. Проверьте `git -c safe.directory='*' -C /opt/hh-autoapplier log -1` и `docker compose ps`, затем запустите Deploy заведомо рабочей версии.

## Первоначальная настройка

Секреты (`POSTGRES_PASSWORD`, ключ LLM, токен Telegram) лежат только в `server/.env` на сервере. В секреты GitHub их не добавлять.

**Уведомления браузера** (#151). В `server/.env` задаются `WEB_PUSH_PUBLIC_KEY`, `WEB_PUSH_PRIVATE_KEY` и контакт `WEB_PUSH_SUBJECT` (например, `mailto:` с адресом администратора). Ключи VAPID — публичная точка P-256 в несжатом виде и 32 байта приватного ключа, оба в base64url без `=`. Приватный ключ хранится только на сервере. Используйте одну пару ключей для всех экземпляров одного стенда. При смене ключей включите подписку на устройствах заново.

Серверу нужен исходящий HTTPS к `fcm.googleapis.com`, браузеру — доступ к веб-интерфейсу по HTTPS. В Chromium откройте «Аккаунт» → «Уведомления браузера» и включите их для устройства. Для приёмки на стенде закройте вкладку, создайте событие проверки и убедитесь, что уведомление открывает «Проверку». На физическом Android повторите в браузере и в установленном приложении. Очередь Telegram обрабатывается отдельно.

**Подключения LLM для выбора пользователем** (#107) — файл `server/llm-providers.env` рядом с `.env` (образец — `server/llm-providers.env.example`, в git и в образ не попадает). Строка — `Llm__Providers__<имя>__<поле>=значение`, поля как у маршрута #104: `Provider`, `BaseUrl`, `ApiKey`, `Model`, `DailyRequestLimit` и др.; другой провайдер или адрес — свой `ApiKey`. Например, ГигаЧат: `Llm__Providers__gigachat__Provider=gigachat`, `…__BaseUrl=https://api.giga.chat/v1`, `…__ApiKey=<ключ>`, `…__Model=GigaChat-2-Max`. Файла нет — подключений нет, задачи идут маршрутами `.env`. Ошибка в подключении (неизвестный провайдер, чужой адрес без ключа, имя не латиницей) не даёт API стартовать — смотреть `docker compose logs api`. Другой путь к файлу — `LLM_PROVIDERS_FILE` в `.env`. После правки — `docker compose up -d` (пересборка не нужна). Миграция `UserLlmSettings` (таблица выбора и колонка `LlmCalls.Connection`) применяется при старте сама.

**Gemini Developer API** (#154) — используйте блок `gemini` из `server/llm-providers.env.example` на тестовом стенде. Укажите отдельный ключ Gemini и модель, доступную проекту. Стенд должен выходить в API из [поддерживаемого региона](https://ai.google.dev/gemini-api/docs/available-regions). После пересоздания API администратор проверяет подключение через `POST /api/llm/check?connection=gemini`. Затем в «Моих моделях» можно выбрать `gemini` для одной задачи и сравнить результат и расход токенов в журнале на выдуманных данных. Если выбранная модель отклоняет `json_object`, повторите проверку с `JsonMode=none`. Вернуть прежнюю модель можно в той же форме.

**Досье о компаниях** (#189) — раздел «Организации». По умолчанию отдельных ключей не нужно: сервер сам читает hh.ru, сайт компании и вакансии, пишет подключённая модель (задача `Organizations`, `LLM_ORGANIZATIONS_*`). Серверу нужен прямой выход в интернет: сайты компаний читаются без прокси. Отзывы и новости добавляет свой SearXNG: в `server/.env` — `COMPOSE_PROFILES=search`, `SEARXNG_SECRET` (`openssl rand -hex 32`) и `ORGANIZATION_SEARCH_WEB_URL=http://searxng:8080`, затем `docker compose up -d`. Поиск Google включает `ORGANIZATION_SEARCH_ENGINE=google`: ключ и модель берутся у подключения Gemini. Он не входит в бесплатный тариф ключа; на платном — 5000 поисковых запросов в месяц бесплатно, дальше $14 за 1000 (цены на октябрь 2026, [актуальные](https://ai.google.dev/pricing)), токены отдельно. Одно досье — несколько поисковых запросов. Отдельный ключ, модель, лимит и выключатель — `ORGANIZATION_SEARCH_*` в `server/.env`.

### Исходящий прокси и бэкапы (сервер, root)

С российского IP Groq и Telegram напрямую не работают, hh.ru работает. VPN — окружение машины (#84): на home-server это Happ, его HTTP-прокси слушает только `127.0.0.1:10809`, и контейнеру он не виден. Relay `hh-proxy-relay` принимает соединения на `172.17.0.1:10810` (адрес хоста в docker0) и передаёт их в Happ. API получает `HTTPS_PROXY` из `server/.env`, hh.ru, Хабр Карьера и ГигаЧат идут напрямую через `NO_PROXY`. Ежедневный бэкап базы — `hh-backup.timer`, хранится 7 дней.

Файлы — в [`server/deploy/`](../server/deploy/), ставит их [`install-host-units.sh`](../server/deploy/install-host-units.sh). `РЕВИЗИЯ` — ветка или тег с этими файлами:

```bash
git -C /opt/hh-autoapplier fetch origin РЕВИЗИЯ
mkdir /root/hh-units && git -C /opt/hh-autoapplier archive FETCH_HEAD server/deploy | tar -x --strip-components=1 -C /root/hh-units
bash /root/hh-units/deploy/install-host-units.sh
rm -rf /root/hh-units
```

**Переход с контейнера xray**, если сервер настраивался по старой схеме. Сейчас работающий API уже ходит на `host.docker.internal:10810`, поэтому relay на том же адресе подхватывает его без перезапуска:

1. Happ подключён: `curl -s -o /dev/null -w '%{http_code}\n' -x http://127.0.0.1:10809 https://api.telegram.org/` — не `000`.
2. Убрать xray и включить relay: `docker rm -f server-xray-1`, затем `systemctl enable --now hh-proxy-relay.socket`.
3. Через relay: `curl -s -o /dev/null -w '%{http_code}\n' -x http://172.17.0.1:10810 https://api.telegram.org/` — не `000`.
4. В `server/.env`: удалить строку `COMPOSE_FILE`; добавить `HTTPS_PROXY=http://host.docker.internal:10810` и `NO_PROXY=hh.ru,.hh.ru,career.habr.com,api.giga.chat,db,localhost,127.0.0.1`; очистить `ADMIN_PASSWORD` и `CORS_ORIGINS`. Пока `COMPOSE_FILE` указывает на удалённый файл, `deploy.sh` откажет до бэкапа, а `docker compose` в каталоге не работает.
5. Правило ufw для relay уже есть, если его нет: `ufw allow in from 172.16.0.0/12 to 172.17.0.1 port 10810 proto tcp`.

**Бэкапы:** `systemctl enable --now hh-backup.timer`, проверить сразу — `systemctl start hh-backup.service && ls -lt /var/backups/hh-autoapplier | head -3`. Журнал: `journalctl -u hh-backup.service -n 20`.

**Сколько хранятся** (#183): ежедневные дампы — 7 дней; дампы перед выкатом — 30 дней, но последние 10 не удаляются никогда. Старые убирает `deploy.sh` после успешного выката (`KEEP_DEPLOY_DAYS`, `KEEP_DEPLOY_DUMPS`). Дампы `pre-deploy-*`, сделанные руками, скрипты не трогают.

**Проверить, что бэкап восстанавливается** (#183): `/usr/local/lib/hh-autoapplier/restore-check.sh` — самый свежий дамп, или путь к файлу первым параметром. Скрипт разворачивает дамп в одноразовый Postgres без сети, печатает последнюю миграцию и число пользователей, вакансий и откликов и удаляет контейнер; боевая база не участвует. На сервер он попадает вместе с остальными файлами `install-host-units.sh`. Запускать после смены версии Postgres и раз в несколько месяцев.

**Выкат вручную**, пока `deploy.yml` нет в `master` и кнопки ещё нет. `ТЕГ` — например `backend-v0.2.0-rc.4`:

```bash
(umask 077 && docker exec server-db-1 pg_dump -U hhapplier -d hhapplier -Fc > /var/backups/hh-autoapplier/pre-deploy-$(date +%Y%m%d-%H%M).dump)
git -C /opt/hh-autoapplier fetch --tags origin
git -C /opt/hh-autoapplier checkout --detach ТЕГ
cd /opt/hh-autoapplier/server && GIT_COMMIT=$(git rev-parse --short HEAD) docker compose up -d --build
curl -s http://127.0.0.1:8080/health
```

**HTTPS за прокси** (#172). Caddy на хосте передаёт API схему и адрес клиента в `X-Forwarded-Proto` и `X-Forwarded-For`; доверенные адреса — `TRUSTED_PROXIES` в `server/.env`, по умолчанию `172.16.0.0/12` (шлюз сети Docker, с него контейнер видит хост). После выката проверить снаружи: в ответе на вход у cookie `hh_auth` есть `secure`, в `curl -sI https://<адрес>/` — `Strict-Transport-Security` и `Content-Security-Policy`. Нет `secure` — шлюз вне доверенной сети (`docker network inspect`): тогда и ограничение частоты входа считает всех клиентов одним адресом. HSTS действует на имя хоста целиком: после первого захода браузер 30 дней открывает по HTTPS и другие порты этого имени.

**Доступ из домашней сети** (#100): `API_BIND=0.0.0.0` в `server/.env`, затем `docker compose up -d`. Сайт и API — `http://<адрес сервера>:8080` (на home-server — `http://192.168.0.104:8080`), без SSH-туннеля. Правило ufw не нужно и не поможет: Docker публикует порты в обход цепочки INPUT, поэтому снаружи сервер закрыт только роутером — порт 8080 на нём не пробрасывать. Трафик — открытый HTTP: пароль и токены идут по домашней сети без шифрования; TLS — #6. Расширение к такому адресу пока не ходит: в `host_permissions` только `127.0.0.1` и `localhost`.

Relay зависит от Happ: после перезагрузки Happ сам не подключается, пока не выполнен вход в KDE, и до этого Groq и Telegram недоступны. Как это решить — `docs/specs/sprint-15.md`, В3.

**Проверка связи** (#132). API раз в 2 минуты (при сбое — раз в 30 с) проверяет направления тем же путём, что и запросы: Telegram (если задан `TELEGRAM_BOT_TOKEN`) и провайдеры LLM с ключом — через `HTTPS_PROXY`, кроме хостов из `NO_PROXY` (ГигаЧат — напрямую), и сам прокси (порт отвечает). Через прокси — `CONNECT host:443` и TLS-рукопожатие с сервисом, без запросов к API, ключей и токенов. Итог: ок, нет связи с прокси, Bad Gateway, таймаут, иная ошибка. Отказали все направления через прокси — сбой «узел VPN» (`vpn`), одно — сбой этого направления (вероятно, сторона сервиса); лежит прокси — сбой `proxy`. Журнал сбоев — таблица `LinkOutages` (начало, конец, причина); в логах API — строки «Связь: …». Состояние — `GET /api/health/links` (только администратор): направления с последним успехом, открытые и последние 20 сбоев, сколько уведомлений ждёт связи. Открытый `/health` не изменился. Узлы Happ проверка не переключает. Настройки — секция `Links` в `appsettings.json` (`Links__Enabled=false` в окружении выключает).

Уведомление, не ушедшее в Telegram за 5 попыток из-за связи (сеть, прокси, таймаут, 429 и 5xx Bot API), не теряется, а ждёт: когда проверка снова видит Telegram, важные досылаются по одному, обычные (отклики на проверке, анкеты) — одним сообщением «📭 Пока не было связи». Старше суток — помечается «устарело» и не досылается. Запасного канала оповещения нет.

### Telegram через webhook (#145)

Без настройки бот опрашивает Telegram сам (polling). С webhook Telegram присылает сообщения и нажатия на `https://<домен>/api/telegram/webhook` через тот же Caddy, что и сайт: новых портов и сертификатов не нужно. Исходящие запросы (ответы, уведомления, установка webhook) по-прежнему идут через `HTTPS_PROXY`.

На home-server webhook не заработал (22.12.2026): он установился, но Telegram сообщил `Connection timed out`, и за три минуты до API не дошёл ни один его запрос, хотя обычные запросы снаружи доходили. Возвращён polling. Повторять, только если изменится сеть.

1. В `server/.env` на сервере, секрет — `openssl rand -hex 32`:

   ```bash
   TELEGRAM_MODE=Webhook
   TELEGRAM_WEBHOOK_URL=https://<домен>/api/telegram/webhook
   TELEGRAM_WEBHOOK_SECRET=<секрет>
   ```

2. `docker compose up -d` в `/opt/hh-autoapplier/server` (пересборка не нужна, если версия уже с #145).
3. `docker compose logs api | grep Telegram` — строка «webhook установлен». «Webhook не включён, бот работает через polling» — ошибка в адресе или секрете, причина там же.
4. Снаружи `curl -s -o /dev/null -w '%{http_code}\n' -X POST https://<домен>/api/telegram/webhook` — `401`: путь открыт, без секрета не пускает. `404` — API работает в режиме polling.
5. Отправить боту `/menu` и нажать кнопку. Не отвечает — посмотреть `last_error_message` и `pending_update_count` (токен берётся из `.env` и на экран не выводится):

   ```bash
   (. <(grep '^TELEGRAM_BOT_TOKEN=' .env); curl -s -x http://172.17.0.1:10810 "https://api.telegram.org/bot$TELEGRAM_BOT_TOKEN/getWebhookInfo")
   ```

   `Connection timed out` — запросы Telegram не доходят до сервера (роутер, провайдер). `401 Unauthorized` — секрет разошёлся: перезапустить API.

**Откат на polling:** `TELEGRAM_MODE=Polling` и `docker compose up -d`. API сам снимет webhook и заберёт накопившиеся сообщения (Telegram хранит их сутки). При откате на версию без #145 webhook надо снять до выката этим же переключением: старая версия его не снимает и получает 409.

По желанию путь можно ограничить в Caddyfile подсетями Telegram `149.154.160.0/20` и `91.108.4.0/22`; если Telegram сменит адреса, бот замолчит.

### Журнал запросов (#184)

API пишет в лог строку на каждый запрос к `/api`: метод, путь, статус, время и чем вошли (`токен` — расширение, `вход по паролю` — веб). `/health` и удачная раздача страниц не пишутся, неудачные запросы (4xx, 5xx) — всегда. Строки запроса (`?…`), адресов, email, заголовков, cookie, токенов и тел в журнале нет. 499 — клиент ушёл, не дождавшись ответа.

```bash
cd /opt/hh-autoapplier/server
docker compose logs -t --since 1h api | grep 'Запрос '            # время — UTC
docker compose logs -t api | grep -E 'Запрос .* → (4|5)[0-9]{2}'  # только неудачные
zcat /var/backups/hh-autoapplier/api-logs-*.log.gz | grep 'Запрос '  # до последних выкатов
```

Ротация — в `docker-compose.yml`: у `api` и `db` до 5 файлов по 20 МБ. Действует после пересоздания контейнера, то есть с ближайшего выката. Убрать журнал — `Logging__LogLevel__HhAutoApplier.Http: None` в окружении `api`.

**Caddy (на сервере не применено: настройками Caddy займётся отдельная админка, решение владельца 2026-12-22).** Журнал API не покажет запрос, который до API не дошёл: API лежит или перезапускается (502). Для этого — журнал Caddy, в блок сайта в Caddyfile. Без `format filter` в файл попали бы токен `X-Api-Key` и строка запроса:

```caddyfile
log {
	output file /var/log/caddy/hh-autoapplier.log {
		roll_size 20MiB
		roll_keep 5
		roll_keep_for 720h
	}
	format filter {
		wrap json
		fields {
			request>headers delete
			resp_headers delete
			request>uri regexp "\?.*" ""
		}
	}
}
```

Копию Caddyfile сохранить, затем `caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile` и `systemctl reload caddy`. Адрес клиента в этом журнале есть. Если `validate` запускался от root, проверить, что файл журнала принадлежит `caddy`, иначе reload не пройдёт.

### Runner (сервер, root)

Скрипт [`server/deploy/install-runner.sh`](../server/deploy/install-runner.sh) скачивает runner в `/opt/actions-runner`, сверяет SHA256, ставит unit и хук. Версия и хеш записаны в скрипте (значения — со [страницы релиза actions/runner](https://github.com/actions/runner/releases)). Дальше runner обновляется сам.

Рабочая копия приложения не трогается, скрипт берётся из коммита во временный каталог. `РЕВИЗИЯ` — ветка с `server/deploy/`, после слияния `master`:

```bash
git -C /opt/hh-autoapplier fetch origin РЕВИЗИЯ
mkdir /root/hh-deploy && git -C /opt/hh-autoapplier archive FETCH_HEAD server/deploy | tar -x --strip-components=1 -C /root/hh-deploy
bash /root/hh-deploy/deploy/install-runner.sh
rm -rf /root/hh-deploy
```

Учётная запись и права:

```bash
useradd --system --create-home --shell /usr/sbin/nologin --groups docker deploy
chown -R deploy:deploy /opt/hh-autoapplier /var/backups/hh-autoapplier /opt/actions-runner
chown -R root:root /opt/actions-runner/hooks
```

Регистрация runner — токен из Settings → Actions → Runners → New self-hosted runner (живёт час):

```bash
cd /opt/actions-runner
runuser -u deploy -- ./config.sh --url https://github.com/kondykov/hh-autoapplier --token ТОКЕН --name home-server --labels home-server --work _work --unattended
chmod 600 /opt/actions-runner/.credentials /opt/actions-runner/.credentials_rsaparams   # config.sh создаёт их читаемыми всеми
systemctl enable --now actions-runner.service
systemctl status actions-runner --no-pager
```

Группа `docker` по правам равна root на этой машине, поэтому главная защита — чтобы на runner не попал чужой код.

После смены владельца `git` от root ругается на чужой каталог: для просмотра используйте `git -c safe.directory='*' ...`, менять репозиторий вручную не нужно.

### GitHub (Settings)

- **Actions → General → Fork pull request workflows**: «Require approval for all external contributors».
- **Actions → General → Workflow permissions**: «Read repository contents and packages permissions» (уже стоит).
- **Environments → New environment** `production` → Deployment branches and tags → Selected → `master`.
- Кнопка появляется, только когда `deploy.yml` есть в ветке по умолчанию (`master`).

## Защита

Репозиторий публичный, и PR из форка мог бы принести workflow с меткой сервера. Поэтому:

- в `deploy.yml` единственный триггер — `workflow_dispatch`, запустить его может только тот, у кого есть запись в репозиторий;
- хук runner `job-started.sh` роняет любую задачу, кроме ручного запуска из `master`, ещё до первого шага;
- обычный CI работает на `ubuntu-latest`. Метку `home-server` в других workflow не использовать;
- runner работает под `deploy`, а не под root.
