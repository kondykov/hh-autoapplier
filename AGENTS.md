# AGENTS.md — hh-autoapplier

Личный полуавтоматический инструмент откликов на hh.ru: MV3-расширение (TypeScript) + backend (ASP.NET Core 10, PostgreSQL). Общаться по-русски, кратко.

Файл для любых ИИ-агентов. Это единственный источник инструкций: файлы конкретных инструментов (`CLAUDE.md`) только ссылаются сюда, отдельные копии правил не заводить.

## Commands
```powershell
# Всё — из корня репозитория: npm workspaces (extensions/hh, web, packages/ui), один npm install / npm ci в корне
npm run typecheck                 # tsc --noEmit во всех workspaces (расширение, веб, UI kit)
npm run lint                      # ESLint по TypeScript (eslint.config.js): забытые await, неиспользуемое
npm test                          # vitest во всех workspaces: extensions/hh/tests, web/tests, packages/ui/tests
npm run build                     # расширение → extensions/hh/dist (content.js, background.js, options, sidepanel; esbuild)
npm run build:web                 # веб web/ → server/src/HhAutoApplier.Api/wwwroot (генерируется, не в git); нужен до dotnet test и запуска API без Docker
node extensions/hh/scripts/dev-browser.mjs      # Chromium с расширением из extensions/hh/dist, профиль .profile в корне, CDP :9222
node extensions/hh/scripts/cdp-queue-dry-run.mjs # пробный проход очереди в запущенном dev-браузере: журнал и снимок формы, без отправки
node extensions/hh/scripts/cdp-inspect.mjs [--form] # read-only: вкладки dev-браузера, флаги очереди/пробного режима, снимок формы
node extensions/hh/scripts/site-check.mjs # регулярный пробный прогон (#182): поиск, формы, чаты на живом hh.ru, отчёт в .site-check/reports; ничего не отправляет, backend не нужен; первый раз — с --login
node scripts/db-query.mjs "select ..." # read-only запрос к базе docker compose
node scripts/server.mjs inspect   # read-only снимок сервера backend по SSH (Debian 13; хост — псевдоним home-server-root из ~/.ssh/config)
node scripts/server.mjs ps "..."  # pwsh на сервере по SSH (UTF-8); --windows — Windows PowerShell; изменения на сервере — только по решению владельца
node scripts/gh-task.mjs status 86 "In Progress"  # статус в Project #5, done N --comment, board, ci --wait (справка — без аргументов)
node scripts/release-check.mjs [--release|--final]  # версии перед релизом: согласованность файлов, занятые теги, изменения без новой версии (без параметров идёт в npm test)
node scripts/real-check.mjs --env server/.env --query "..." --ids 1,2 --report <файл>  # живой прогон на настоящих hh.ru и LLM: одноразовая Postgres, API на :8093, отчёт; тратит запросы, откликов не отправляет
cd server; dotnet test            # xunit (нужен запущенный Docker — Postgres для тестов API в Testcontainers); веб — после npm run build:web
cd server; docker compose up -d --build   # postgres:17 + api на 127.0.0.1:8080; контекст образа — корень репозитория, веб собирается в образе
```
Расширение читается только при старте браузера: после `build` браузер перезапускать (спросить, если у владельца открыта страница).

## Версии
У расширения и backend версии свои, совместимость между ними — номер контракта API (#77). Мажорная версия обеих частей — 0, пока сервис в альфа- и бета-тестировании (решение владельца 2026-11-09): не поднимать без его слова.
Флагман системы — сервер (backend), расширение — один из его клиентов (решение владельца 2026-11-18, #125): релиз называется по версии backend, отметка Latest в GitHub Releases — у backend.
- Версии не поднимаются по задачам: только в ветке релиза — `-rc.N` на время сбора, итоговая перед слиянием релиза в `develop` (см. «Релиз»)
- Расширение: `extensions/hh/manifest.json`, `extensions/hh/package.json`, `package-lock.json` (корень) — вместе, если в релизе есть изменения `extensions/hh/src` или `packages/ui`
- Backend: `server/Directory.Build.props` — если в релизе есть изменения `server/src` (SemVer); `GET /api/version` отдаёт версию, коммит и контракт
- Контракт: `ApiContract.Version` и `API_VERSION` в `extensions/hh/src/api/version.ts` — поднимать в задаче, а не при релизе, вместе и только при несовместимом изменении (удалили или переименовали поле или эндпоинт, поменяли смысл статуса); новое необязательное поле контракт не меняет. Расхождение ловит `npm test`
- Известное расхождение контракта не даёт запустить очередь; сборка без `/api/version` — предупреждение
- Сборка образа с коммитом: `GIT_COMMIT=$(git rev-parse --short HEAD) docker compose up -d --build`
- Релиз (порядок с 2026-11-16): ветки задач → ветка релиза → `develop` → `master`. Перед сбором — issue о релизе: какие задачи включить, какие оставить и почему, версия расширения и backend; состав и версию согласовать с владельцем. По просьбе владельца ветка релиза `release-<версия backend>` (например, `release-0.5.0`; не `release/0.5.0`) ответвляется от `develop`, в неё сливаются ветки задач из согласованного состава, там релиз собирается и проверяется. Два релиза одновременно — каждый в своей ветке. Проверенный и согласованный владельцем релиз сливается в `develop`, затем `develop` — в `master`. Пока идёт сбор, версия каждой выпускаемой части — с суффиксом `-rc.N`: например, `0.5.0-rc.1` в `server/Directory.Build.props` и `0.8.0-rc.1` в `extensions/hh/package.json`, `package-lock.json`, теги `backend-v0.5.0-rc.1` и `ext-v0.8.0-rc.1`, GitHub Release с отметкой pre-release. В `manifest.json` поле `version` без суффикса (Chrome принимает только цифры с точками), метка — в `version_name`; при выпуске `version_name` убрать. Перед слиянием релиза в `develop` — итоговые версии отдельным коммитом в ветке релиза; на merge-коммит `develop` → `master` — аннотированный тег `backend-v<версия>`, если менялся backend, и `ext-v<версия>`, если менялось расширение; GitHub Release — по одному на каждую выпущенную часть: «Backend Y» на `backend-v…` с отметкой Latest и «Расширение X» на `ext-v…` без неё (Latest у GitHub один); в описании — список изменений, совместимая версия другой части и контракт API. Релиз только расширения — один релиз расширения без Latest, Latest остаётся у backend. Общей версии проекта нет, релиз называется по версии backend; в релизе без изменений backend — по версии расширения. До первого релиза backend после 2026-11-18 Latest стоит на `ext-v0.7.2`, задним числом не переносить. Разрывы в номерах допустимы: важен только рост, Chrome обновляет расширение лишь при большем `version` в `manifest.json`. Невыпущенный pre-release не удалять, а дописать в описание, в какой релиз он вошёл

## Testing
- Чистая логика расширения — тесты в `extensions/hh/tests/` (vitest + happy-dom), без живого hh.ru; разметка формы отклика hh.ru — `extensions/hh/tests/fixtures/response-form.ts` (по живой странице), её же брать для новых тестов конвейера
- Веб — `web/tests/` (vitest + happy-dom): роутинг, расчёты дашборда, разделы; UI kit — `packages/ui/tests/`
- Backend — `server/tests/HhAutoApplier.Tests`
- Перед «готово»: lint + typecheck + test + build (веб — ещё `build:web`; или `dotnet format --verify-no-changes` + `dotnet test`); то же гоняет CI (`.github/workflows/ci.yml`) на каждый push, плюс проверку, что модель EF совпадает с миграциями
- Живую страницу проверять read-only через CDP; не нажимать «Отправить». Перед открытием вакансии убедиться, что очередь выключена и пробный режим включён — режим очереди переживает перезапуск браузера. Перед закрытием или перезапуском dev-браузера проверить вкладки: открыто что-то кроме стартовой страницы — спросить владельца

## Project Structure
Верхний уровень (#131): `server/` — backend, `web/` — сайт, `extensions/` — расширения браузера (сейчас одно — `extensions/hh`), `packages/` — общий код (UI kit), `scripts/` — общие инструменты репозитория (сервер по SSH, база, задачи GitHub, живой прогон), `docs/`. npm — workspaces корневого `package.json`.
- `extensions/hh/` — MV3-расширение для hh.ru: `manifest.json`, `scripts/` (сборка, dev-браузер, CDP-проверки), `src/`, `tests/`. Дальше пути — от `extensions/hh/src`:
  - `content/main.ts` — композиция; `core/` — Controller (сборка и выбор шага), settings, config, selectors; `pages/*-step.ts` — шаги страниц (выдача → сервер, очередь, отказы) на `StepContext`
  - `{apply,search,resume,report,questions,rejects,letters,captcha,dom,infra}` — модули
  - `shared` — общее без hh.ru (панель, тема, протокол панели; вместе с `infra`): не импортирует hh-специфичное, кроме UI kit, — проверяет `extensions/hh/tests/settings.test.ts`. `sidepanel` — боковая панель, `options` — страница настроек (#123)
  - `api` — клиент backend и транспорт; `background/main.ts` — service worker, через который идут все запросы к backend (со страницы hh.ru Chrome блокирует запросы в локальную сеть)
- `packages/ui/` — UI kit, пакет `@hh-autoapplier/ui` (#129): `src/tokens.css`, `src/icons.svg`, `src/ui.ts`, `src/ui.css`; импортируют веб и расширение (`import … from "@hh-autoapplier/ui"`, стили — `@hh-autoapplier/ui/ui.css`)
- `web/` — веб-интерфейс backend на TS (#130): `src/main.ts` — каркас (навигация, вход), `src/router.ts` — разделы на путях (`/review`, `/vacancies?status=…`), `src/pages/` — разделы, `src/api/` — типы ответов и fetch; `old/` — прежний интерфейс на время перехода (#248), заморожен, новое туда не переносить; `scripts/build.mjs` (esbuild, имена с отпечатком) собирает в `wwwroot`, раздаёт тот же ASP.NET (`Api/WebInterface.cs`)
- `server/src/HhAutoApplier.{Domain,Application,Infrastructure,Api}` — DDD + CQRS: агрегаты, команды/запросы, EF и источники, контроллеры (`docs/adr/0001-backend-ddd-cqrs.md`)
- `server/deploy/` — деплой backend на сервер по кнопке через self-hosted runner (`docs/DEPLOY.md`); метку `home-server` в других workflow не использовать
- `docs/` — для людей; план доработок — `docs/ROADMAP.md`

## Code Style
```ts
// ✅ селектор из реестра extensions/hh/src/core/selectors.ts
qs<HTMLElement>(SELECTORS.responseModalClose)?.click();
// ❌ document.querySelector('[data-qa="..."]') в логике
```
```csharp
// ✅ сценарий = Command/Query + Handler в Application; правила — в методах агрегатов Domain; контроллер только вызывает обработчик
// ❌ логика в контроллере или Program.cs; публичные сеттеры у агрегатов; HasData (сидировать через DbSeeder)
```
Новое поле конфига — и в дефолты, и в слияние `loadConfig`.
UI веба и расширения — только из UI kit (`packages/ui/src/`: `tokens.css`, `icons.svg`, `ui.ts`, `ui.css`; `docs/design/ui-kit.md`): своих цветов, копий стилей и разметки повторяющихся блоков в разделах нет. Нужного элемента нет — сначала добавить в kit и витрину `/kit`, потом использовать (решение владельца 2026-11-18, #129).

## Git Workflow
- Новая задача — новая ветка `№№-task_name` от `develop`, №№ — номер issue (например, `78-queue_captcha`). Цепочка взаимосвязанных задач, находящихся в работе, — в ветке родительской задачи; если родитель уже в Done — в новой ветке
- Коммит в ветку задачи; в конце сообщения трейлер `Co-authored-by:` агента, который делал изменения
- Push ветки задачи — без отдельного вопроса, после локальных typecheck/test/build (или `dotnet test`). Готовая задача остаётся в своей ветке до сбора релиза
- В `develop` попадают только изменения, готовые к релизу (правило владельца от 2026-11-16): сливаются ветки релизов, а не задач, и только после полного тестирования и согласования с владельцем; работу субагента согласует архитектор — агент, который его запустил. Без согласования в `develop` ничего не сливать, даже при зелёном CI
- `develop` — последнее готовое состояние, от него ответвляются новые ветки, worktree и субагенты; `master` (релизная) в разработке не участвует. Worktree мог создаться от `master` — проверить базу перед началом работы
- После push дождаться CI; красный CI — чинить сразу, это часть задачи
- Спецификация спринта — `docs/specs/sprint-NN.md`: цель, состав задач, решения владельца, что меняется (миграции, контракт API, настройки), критерии приёмки и что проверяется только вживую, оценка версии (минорная или патч, ориентир вроде `~0.7`; точный номер — в issue о релизе). Issues не дублировать, а ссылаться на нужный раздел. После спринта файл не поддерживается, долгоживущие решения — в `docs/ROADMAP.md`. Для мелких правок и багфиксов достаточно issue
- Задачи — GitHub Issues, карта и порядок — `docs/ROADMAP.md`; в коммите `refs #N`; заводить issues под найденные задачи — можно, с метками
- Статус задачи — поле Status в Project #5 (https://github.com/users/kondykov/projects/5), его ведёт агент:
  - **Backlog** — пул всех задач вне спринта в работе: новые issues кладутся сюда
  - **Todo** — только задачи спринта в работе (если у текущего остались одни Waiting — следующего). Спринт закрылся (все задачи Done) — задачи следующего из Backlog в Todo
  - **Todo** → **In Progress** — в момент, когда берёшь задачу, до первой правки
  - **In Progress** → **Waiting** — код запушен и CI зелёный, но задача ждёт проверки (живой прогон, проверка владельцем) или связанной задачи и в релиз ещё не может. Issue остаётся открытым; в комментарии — коммит, что проверено, чего ждёт
  - → **Done** — всё проверено и ничего не ждёт: issue закрыть с комментарием о коммите и о том, что проверено и что нет; поставить «Начало»/«Срок»
  - Варианты поля Status не менять через API: замена списка вариантов стирает статусы всех задач
- PR, merge в `master` (до 2026-10-25 — `main`), удаление веток и issues — только по просьбе
- PR от посторонних авторов (не владелец, в том числе из форков) не сливать ни в какую ветку без отдельного подтверждения владельца: сначала показать автора, что меняет PR и что из этого попадёт в код. Общая просьба вроде «закрой PR» подтверждением не считается

## Boundaries
- ✅ Править `extensions/`, `web/`, `packages/`, `server/`, `docs/`; запускать тесты/сборку; локальный docker compose
- ✅ Без вопроса (разрешение владельца от 2026-10-24): push веток задач (слияние в `develop` — только по согласованию, см. Git Workflow), закрытие сделанных issues, запуск Docker Desktop и dev-браузера, read-only проверки на hh.ru
- ⚠️ Спросить: новые зависимости, миграции EF, смена задержек/лимитов, перезапуск dev-браузера, если у владельца открыта страница
- ❌ Реальные отклики без согласия (режим «из очереди» проверять только в пробном режиме — «Пробный» в панели); коммит `letter.local.txt`, `server/.env`, `.profile/`, токенов; обход/автоматическое решение капчи

→ Full rules: .rules/ (начать с `.rules/_index.md`, статус — `.rules/context/task.md`, план — `docs/ROADMAP.md`)
