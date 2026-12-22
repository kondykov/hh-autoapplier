import { chromium } from "playwright";

// Один проход режима «из очереди» в пробном режиме через CDP запущенного dev-браузера (extensions/hh/scripts/dev-browser.mjs).
// Отказывается работать, если пробный режим выключен или очередь уже идёт.
// Печатает журнал панели и снимок формы (резюме, анкета, письмо) на каждом «готов к отправке».
// «Отправить» не нажимает расширение; скрипт сам ничего на hh.ru не нажимает, кроме запуска очереди командой панели.
const TIMEOUT_MS = 6 * 60 * 1000;

const browser = await chromium.connectOverCDP("http://127.0.0.1:9222");
const ctx = browser.contexts()[0];
const sw = ctx.serviceWorkers()[0] ?? (await ctx.waitForEvent("serviceworker", { timeout: 20000 }));

const flags = () =>
  sw.evaluate(async () => {
    const all = await chrome.storage.local.get(null);
    const key = Object.keys(all).find((k) => all[k] && typeof all[k] === "object" && "queueRunning" in all[k]);
    // До #207 вместо submitMode хранилась галочка queueDryRun
    const config = all.hh_autoapply_config;
    return { queueRunning: all[key]?.queueRunning, dryRun: config?.submitMode ? config.submitMode === "dry" : config?.queueDryRun };
  });

const start = await flags();
console.log("флаги:", JSON.stringify(start));
if (start.queueRunning || start.dryRun !== true) {
  console.log("Отмена: нужен пробный режим и выключенная очередь");
  process.exit(1);
}

const snapshot = (page) =>
  page.evaluate(() => ({
    url: location.href,
    resume: document.querySelector('[data-qa="resume-title"]')?.textContent.trim().slice(0, 60),
    questions: [...document.querySelectorAll('[data-qa="task-body"]')].map((b) => ({
      q: b.querySelector('[data-qa="task-question"]')?.textContent.replace(/\s+/g, " ").trim().slice(0, 90),
      checked: [...b.querySelectorAll("input:checked")].map((i) => i.closest("label")?.textContent.replace(/\s+/g, " ").trim()),
      text: [...b.querySelectorAll("textarea")].map((t) => t.value),
    })),
    // Поле письма — textarea вне вопросов анкеты и вне панели расширения
    letter: [...document.querySelectorAll("textarea")]
      .find((t) => !t.closest('[data-qa="task-body"]') && !t.closest("#hh-autoapply-panel"))?.value.slice(0, 200),
  }));

const watch = (page) =>
  page.on("console", async (m) => {
    const text = m.text();
    if (!text.includes("[HH-AutoApply]")) return;
    console.log(" >", text.replace(/%c\[HH-AutoApply\] /, "").replace(/ color:#[0-9A-F]+;font-weight:bold$/i, ""));
    if (text.includes("готов к отправке")) console.log("   форма:", JSON.stringify(await snapshot(page).catch((e) => e.message)));
  });
ctx.pages().forEach(watch);
ctx.on("page", watch);

// Старт очереди — командой во вкладку hh.ru тем же сообщением, что шлёт боковая панель (#123): панель на странице
// в закрытом shadow root, а в боковом режиме её на странице нет вовсе
const page = ctx.pages().find((p) => p.url().includes("hh.ru")) ?? ctx.pages()[0];
await page.waitForLoadState("domcontentloaded");
const state = await sw.evaluate(async () => {
  const [tab] = await chrome.tabs.query({ url: ["*://hh.ru/*", "*://*.hh.ru/*"] });
  if (!tab?.id) return null;
  // Content script может ещё грузиться — несколько попыток
  for (let i = 0; i < 15; i++) {
    try {
      return await chrome.tabs.sendMessage(tab.id, { type: "panel-request", command: { kind: "queue.toggle" } });
    } catch {
      await new Promise((r) => setTimeout(r, 2000));
    }
  }
  return null;
});
if (!state) {
  console.log("Отмена: нет вкладки hh.ru с расширением");
  process.exit(1);
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const isRunning = async () => (await flags().catch(() => ({ queueRunning: true }))).queueRunning;

// Остановка записью в хранилище: вкладка, ведущая очередь, примет её как «Стоп» из другой вкладки (#51) — страница ни при чём
const stopQueue = () =>
  sw.evaluate(async () => {
    const all = await chrome.storage.local.get(null);
    const key = Object.keys(all).find((k) => all[k] && typeof all[k] === "object" && "queueRunning" in all[k]);
    await chrome.storage.local.set({ [key]: { ...all[key], queueRunning: false, queueCurrent: null, queueSubmitted: null } });
  });

const began = Date.now();
await sleep(3000);
let running = await isRunning();
while (running && Date.now() - began < TIMEOUT_MS) {
  await sleep(2000);
  running = await isRunning();
}

const timedOut = running;
if (timedOut) {
  console.log("Таймаут: останавливаю очередь");
  // Вкладка-владелец могла записать своё состояние поверх — проверяем и повторяем
  for (let attempt = 0; attempt < 5 && running; attempt++) {
    await stopQueue().catch((e) => console.log("не удалось записать остановку:", e.message));
    await sleep(2000);
    running = await isRunning();
  }
  if (running) console.log("ОЧЕРЕДЬ НЕ ОСТАНОВЛЕНА: нажмите «Стоп очередь» в панели");
}
console.log("итог:", JSON.stringify(await flags().catch((e) => e.message)));
// Без browser.close(): он закрыл бы dev-браузер владельца
process.exit(timedOut ? 1 : 0);
