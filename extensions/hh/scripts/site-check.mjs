import { build } from "esbuild";
import { execFileSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { createServer } from "node:http";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { chromium } from "playwright";
import { blockerIn, headline, judge, MARKS, report } from "./site-check-report.mjs";

const USAGE = `node extensions/hh/scripts/site-check.mjs [параметры]

Регулярный пробный прогон (#182): расширение на живом hh.ru, чтобы вовремя заметить изменения страниц.
Поиск → формы отклика → чаты. Ничего не отправляет: пробный режим, и запросы на изменение к hh.ru не пропускаются.
Backend не нужен: вместо него заглушка на 127.0.0.1, рабочая очередь и статусы не участвуют.

  --login              первый запуск: войти в hh.ru в отдельном профиле браузера
  --extension <папка>  собранное расширение (по умолчанию extensions/hh/dist)
  --query <текст>      поиск на hh.ru (по умолчанию «C# разработчик»)
  --out <папка>        профиль браузера и отчёты (по умолчанию .site-check в корне)
  --notify             показать итог уведомлением Windows
  --schedule <когда>   запускать каждую неделю через планировщик Windows, например "Sunday 12:00"
  --unschedule         убрать из планировщика
  --headless, --browser <путь>  без окна и со своим Chromium

Код выхода: 0 — порядок, 1 — похоже, страницы поменялись, 2 — проверить не вышло (нет входа, капча)`;

const here = dirname(fileURLToPath(import.meta.url));
const TASK = "HH AutoApplier - site check";
// Форм хватает нескольких: каждая открытая — нагрузка на hh.ru
const FORMS = 3;
const CANDIDATES = 10;
const QUEUE_MS = 10 * 60_000;
// Между вакансиями расширение ждёт до 15 с: молчит дольше — застряло
const SILENCE_MS = 90_000;
// Обычный вежливый текст: он только вписывается в форму
const LETTER = "Здравствуйте.\nМеня заинтересовала ваша вакансия.";

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitFor(check, timeoutMs, stepMs = 1000) {
  for (const end = Date.now() + timeoutMs; ;) {
    const value = await check();
    if (value || Date.now() >= end) return value;
    await sleep(stepMs);
  }
}

// К hh.ru уходит только чтение; из остального — статистика и проверка браузера самого hh.ru.
// Так отклик не уйдёт, даже если hh.ru попробует отправить его сам при открытии страницы (#201)
const HARMLESS = /^https:\/\/(sentry\.hh\.ru\/|([\w-]+\.)?hh\.ru\/(anatskytics|api\/fl)(\?|$))/;
export const isAllowed = (method, url) => {
  const { hostname } = new URL(url);
  const hh = hostname === "hh.ru" || hostname.endsWith(".hh.ru");
  return !hh || ["GET", "HEAD", "OPTIONS"].includes(method) || HARMLESS.test(url);
};

// Заглушка backend: отдаёт очередь и запоминает, что прислало расширение. Тексты чатов не хранятся
export async function startBackend(seen) {
  const token = randomUUID();
  const queue = [];
  const enough = () => seen.journal.filter((l) => l.includes(MARKS.ready)).length >= FORMS;
  const server = createServer(async (req, res) => {
    const reply = (status, body = {}) => res.writeHead(status, { "Content-Type": "application/json" }).end(JSON.stringify(body));
    let raw = "";
    for await (const chunk of req) raw += chunk;
    if (req.headers["x-api-key"] !== token) return reply(401);
    const body = raw ? JSON.parse(raw) : {};
    const path = req.url.split("?")[0];

    if (path === "/api/queue") return reply(200, enough() ? [] : queue);
    if (path === "/api/resumes" || path === "/api/dialogs/replies") return reply(200, []);
    // Контракт API проверяют другие тесты: без версии расширение только предупредит
    if (path === "/api/version") return reply(404);
    if (path === "/api/import") {
      seen.cards = body.vacancies;
      return reply(200, { received: body.vacancies.length, added: 0, queued: 0, skipped: 0, waiting: 0 });
    }
    if (path === "/api/dialogs") {
      const waiting = body.chats.filter((c) => c.fromEmployer && c.state !== "DISCARD").slice(0, 20);
      seen.chats = { total: body.chats.length, waiting: waiting.length, withHistory: waiting.filter((c) => c.history?.length).length };
      return reply(200, { received: body.chats.length, newMessages: 0, rejected: 0, invited: 0, autoReplies: [] });
    }
    if (path.endsWith("/questionnaire")) seen.questionnaires.push(body.questions);
    if (path.endsWith("/status")) seen.statuses++;
    return reply(200);
  });
  await new Promise((r) => server.listen(0, "127.0.0.1", r));
  return { url: `http://127.0.0.1:${server.address().port}`, token, queue, close: () => server.close() };
}

const launch = (options, args = []) =>
  chromium.launchPersistentContext(join(options.out, "profile"), {
    headless: options.headless,
    executablePath: options.browser,
    viewport: options.headless ? { width: 1366, height: 900 } : null,
    locale: "ru-RU",
    args,
  });

const signedIn = async (ctx) => (await ctx.cookies("https://hh.ru")).some((c) => c.name === "hhrole" && c.value === "applicant");

async function login(options) {
  const ctx = await launch(options);
  const page = ctx.pages()[0] ?? (await ctx.newPage());
  await page.goto("https://hh.ru/account/login", { waitUntil: "domcontentloaded" });
  console.log("Войдите в hh.ru в открывшемся окне: оно закроется само");
  const ok = await waitFor(() => signedIn(ctx).catch(() => null), 15 * 60_000);
  await sleep(ok ? 3000 : 0);
  await ctx.close();
  console.log(ok ? "Вход сохранён" : "Входа нет: запустите ещё раз");
  return ok ? 0 : 2;
}

// Снимки сбоев (#206) складывает само расширение; файл собирает его же код
async function saveSnapshots(control, dir, stamp) {
  const { outputFiles } = await build({ entryPoints: [resolve(here, "../src/failures/store.ts")], bundle: true, write: false, format: "esm" });
  const { FAILURES_KEY, failureFile } = await import(`data:text/javascript;base64,${Buffer.from(outputFiles[0].contents).toString("base64")}`);
  const failures = await control.evaluate(async (key) => (await chrome.storage.local.get(key))[key] ?? [], FAILURES_KEY);
  return failures.map((failure, i) => {
    const file = `${stamp}-${i + 1}.html`;
    writeFileSync(join(dir, file), failureFile(failure));
    return file;
  });
}

// prepare — подмена hh.ru в проверке самого скрипта
export async function check(options, prepare = async () => {}) {
  const seen = { blocker: null, links: 0, cards: [], journal: [], forms: [], questionnaires: [], chats: null, blocked: [], statuses: 0, timedOut: false };
  const manifest = JSON.parse(readFileSync(join(options.extension, "manifest.json"), "utf8"));
  const stamp = new Date().toLocaleString("sv").replace(/:/g, "-").replace(" ", "_");
  const reports = join(options.out, "reports");
  mkdirSync(reports, { recursive: true });

  const backend = await startBackend(seen);
  const ctx = await launch(options, [`--disable-extensions-except=${options.extension}`, `--load-extension=${options.extension}`]);
  let snapshots = [];
  try {
    await prepare(ctx);
    await ctx.route("**/*", (route) => {
      const request = route.request();
      if (isAllowed(request.method(), request.url())) return route.fallback();
      seen.blocked.push({ method: request.method(), url: request.url().split("?")[0] });
      // Переход по 204 оставляет страницу на месте, а не меняет на страницу ошибки
      return request.isNavigationRequest() ? route.fulfill({ status: 204 }) : route.abort();
    });

    // Страница настроек расширения — пульт: доступ к хранилищу и вкладкам, не засыпает, как service worker
    const worker = ctx.serviceWorkers()[0] ?? (await ctx.waitForEvent("serviceworker", { timeout: 20_000 }));
    const control = await ctx.newPage();
    await control.goto(new URL("options.html", worker.url()).toString());
    await control.evaluate(async (server) => {
      await chrome.storage.local.clear();
      await chrome.storage.local.set({
        // queueDryRun — для сборок старше #207
        hh_autoapply_config: { server, submitMode: "dry", queueDryRun: true, importSearch: "site-check", thanksOnReject: false, sendApprovedReplies: false, autoChatSync: false, panelMode: "side" },
      });
    }, { url: backend.url, apiKey: backend.token });
    const queueRunning = () => control.evaluate(async () => (await chrome.storage.local.get("hh_autoapply_state")).hh_autoapply_state?.queueRunning === true);

    const page = await ctx.newPage();
    page.on("console", async (message) => {
      const line = message.text().match(/^%c\[HH-AutoApply\] ([\s\S]*?)(?: color:#\w+;font-weight:bold)?$/)?.[1];
      if (!line) return;
      seen.journal.push(line);
      if (!line.includes(MARKS.ready)) return;
      const form = await page.evaluate(() => ({
        resume: document.querySelector('[data-qa="resume-title"]')?.textContent.trim() ?? "",
        letter: [...document.querySelectorAll("textarea")].find((t) => t.value && !t.closest('[data-qa="task-body"]'))?.value ?? "",
      })).catch(() => null);
      if (form) seen.forms.push(form);
    });
    // Команда расширению на странице — та же, что шлёт боковая панель (#123)
    const command = (kind) => waitFor(() => control.evaluate(async (kind) => {
      for (const tab of await chrome.tabs.query({ url: "https://*.hh.ru/*" }))
        if (await chrome.tabs.sendMessage(tab.id, { type: "panel-request", command: { kind } }).catch(() => null)) return true;
      return false;
    }, kind), 30_000, 2000);

    await page.goto(`https://hh.ru/search/vacancy?text=${encodeURIComponent(options.query)}`, { waitUntil: "domcontentloaded", timeout: 60_000 });
    await sleep(3000);
    seen.blocker = blockerIn(seen.journal);
    const ids = await page.evaluate(() => [...new Set([...document.querySelectorAll('a[href*="/vacancy/"]')].map((a) => a.href.match(/\/vacancy\/(\d+)/)?.[1]).filter(Boolean))]);
    seen.links = ids.length;
    if (!seen.blocker) {
      if (!(await command("search.send"))) seen.journal.push("(расширение не ответило на странице поиска)");
      await waitFor(() => seen.cards.length, 10_000);
    }
    // Выдача видна и без входа: её проверяем в любом случае
    if (!seen.blocker && !(await signedIn(ctx))) seen.blocker = "нет входа в hh.ru: запустите с --login";

    if (!seen.blocker) {
      const candidates = seen.cards.length ? seen.cards : ids.map((id) => ({ id, title: id, company: "" }));
      for (const { id, title, company } of candidates.slice(0, CANDIDATES)) backend.queue.push({ id, title, company, resumeProfile: null, coverLetter: LETTER });
      await command("queue.toggle");
      await sleep(3000);
      let lines = 0;
      let changed = Date.now();
      const ended = await waitFor(async () => {
        if (seen.journal.length !== lines) [lines, changed] = [seen.journal.length, Date.now()];
        if (!(await queueRunning()) || blockerIn(seen.journal)) return "done";
        return Date.now() - changed > SILENCE_MS && "silent";
      }, QUEUE_MS, 2000);
      seen.timedOut = ended !== "done";
      if (await queueRunning()) await command("queue.toggle");
    }
    // Капча или слетевший вход посреди очереди: дальше hh.ru не трогаем
    if (!seen.blocker && !blockerIn(seen.journal)) {
      await command("chats.sync");
      await waitFor(() => seen.chats || seen.journal.some((l) => l.includes(MARKS.chatsFailed)), 90_000);
    }
    snapshots = await saveSnapshots(control, reports, stamp);
  } finally {
    await ctx.close();
    backend.close();
  }

  const result = judge(seen);
  const file = join(reports, `${stamp}.md`);
  writeFileSync(file, report(result, seen, { at: new Date().toLocaleString("ru-RU"), version: manifest.version_name ?? manifest.version, snapshots }));
  return { result, file, seen };
}

const powershell = (script) =>
  execFileSync("powershell.exe", ["-NoProfile", "-EncodedCommand", Buffer.from(`$ProgressPreference='SilentlyContinue'; $ErrorActionPreference='Stop'; ${script}`, "utf16le").toString("base64")], { stdio: "inherit" });
const quoted = (text) => `'${text.replace(/['\u2018\u2019]/g, "$&$&")}'`;

function notify(title, text, file) {
  if (process.platform !== "win32") return;
  const xml = (s) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/"/g, "&quot;");
  const link = `file:///${encodeURI(file.replace(/\\/g, "/"))}`;
  const toast = `<toast activationType="protocol" launch="${xml(link)}"><visual><binding template="ToastGeneric"><text>${xml(title)}</text><text>${xml(text)}</text></binding></visual></toast>`;
  try {
    powershell(`[Windows.UI.Notifications.ToastNotificationManager,Windows.UI.Notifications,ContentType=WindowsRuntime] | Out-Null
[Windows.Data.Xml.Dom.XmlDocument,Windows.Data.Xml.Dom,ContentType=WindowsRuntime] | Out-Null
$xml = New-Object Windows.Data.Xml.Dom.XmlDocument; $xml.LoadXml(${quoted(toast)})
[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\WindowsPowerShell\\v1.0\\powershell.exe').Show((New-Object Windows.UI.Notifications.ToastNotification $xml))`);
  } catch (e) {
    console.log(`Уведомление не показано: ${e.message.split("\n")[0]}`);
  }
}

// Пропущенный запуск (компьютер был выключен) выполнится при следующем включении
function schedule(when, options) {
  const [, day, time] = when.match(/^(\w+) (\d{1,2}:\d{2})$/) ?? [];
  if (!day) throw new Error('время — день недели по-английски и часы, например "Sunday 12:00"');
  const args = [fileURLToPath(import.meta.url), "--notify", "--extension", options.extension, "--out", options.out, "--query", options.query];
  powershell(`$action = New-ScheduledTaskAction -Execute ${quoted(process.execPath)} -Argument ${quoted(args.map((a) => `"${a}"`).join(" "))}
$trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek ${quoted(day)} -At ${quoted(time)}
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 30)
Register-ScheduledTask -TaskName ${quoted(TASK)} -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null`);
  console.log(`В планировщике: «${TASK}», ${when}`);
}

async function main() {
  const { values } = parseArgs({
    options: {
      login: { type: "boolean" }, headless: { type: "boolean", default: false }, notify: { type: "boolean" }, unschedule: { type: "boolean" }, help: { type: "boolean" },
      extension: { type: "string", default: resolve(here, "../dist") }, out: { type: "string", default: resolve(here, "../../../.site-check") },
      query: { type: "string", default: "C# разработчик" }, browser: { type: "string" }, schedule: { type: "string" },
    },
  });
  if (values.help) return console.log(USAGE), 0;
  const options = { ...values, extension: resolve(values.extension), out: resolve(values.out) };
  if (options.unschedule) return powershell(`Unregister-ScheduledTask -TaskName ${quoted(TASK)} -Confirm:$false`), 0;
  if (options.schedule) return schedule(options.schedule, options), 0;
  if (options.login) return login(options);

  try {
    const { result, file } = await check(options);
    const { title, text } = headline(result);
    console.log(readFileSync(file, "utf8"));
    console.log(`Отчёт: ${file}`);
    if (options.notify) notify(title, text, file);
    return { ok: 0, warn: 0, fail: 1, blocked: 2 }[result.state];
  } catch (e) {
    console.error(e);
    if (options.notify) notify("Проверка hh.ru не запустилась", e.message.split("\n")[0], options.out);
    return 2;
  }
}

if (process.argv[1] === fileURLToPath(import.meta.url)) process.exitCode = await main();
