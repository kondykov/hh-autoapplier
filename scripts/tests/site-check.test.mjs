import assert from "node:assert/strict";
import { readdirSync, readFileSync } from "node:fs";
import { test } from "node:test";
import { isAllowed, startBackend } from "../../extensions/hh/scripts/site-check.mjs";
import { headline, judge, MARKS, report } from "../../extensions/hh/scripts/site-check-report.mjs";

const card = { id: "1", title: "Разработчик", company: "Acme", description: "" };
const form = { resume: "C#", letter: "Здравствуйте" };
const good = (over = {}) => ({
  blocker: null, links: 1, cards: [card], forms: [form], questionnaires: [], chats: { total: 3, waiting: 1, withHistory: 1 }, blocked: [], statuses: 0, timedOut: false,
  journal: ['"Разработчик": откликов на hh.ru — 5', `Пробный режим: "Разработчик" ${MARKS.ready}`], ...over,
});
const stateOf = (seen, name) => judge(seen).checks.find((c) => c.name === name)?.state;

test("всё на месте — порядок", () => {
  const result = judge(good());
  assert.equal(result.state, "ok");
  assert.equal(headline(result).text, "все проверки прошли");
});

test("карточки есть, а расширение их не видит — страницы поменялись", () => {
  const seen = good({ cards: [], links: 50 });
  assert.equal(judge(seen).state, "fail");
  assert.equal(stateOf(seen, "Поиск вакансий"), "fail");
});

test("форма: сломанная кнопка, пропавшее письмо, непрочитанная анкета", () => {
  assert.equal(stateOf(good({ journal: [MARKS.noSubmit] }), "Форма отклика"), "fail");
  assert.equal(stateOf(good({ forms: [{ resume: "C#", letter: "" }] }), "Письмо в форме"), "fail");
  assert.equal(stateOf(good({ questionnaires: [[{ question: "Готовы?", type: "Radio", options: [] }]] }), "Анкета работодателя"), "fail");
  assert.equal(stateOf(good({ questionnaires: [[{ question: "Готовы?", type: "Text", options: [] }]] }), "Анкета работодателя"), "ok");
  assert.equal(stateOf(good({ journal: [MARKS.survey] }), "Анкета работодателя"), "fail");
});

test("вакансии без формы не открывались: не поломка, но форма не проверена", () => {
  const seen = good({ forms: [], journal: [`Пробный режим: "Разработчик" не открываю — ${MARKS.quick}`] });
  assert.equal(judge(seen).state, "warn");
});

test("нет входа и капча — «не вышло», а не поломка", () => {
  for (const seen of [good({ blocker: "нет входа", journal: [], forms: [], chats: null }), good({ journal: ["Капча: работа на паузе"], forms: [], chats: null })])
    assert.equal(judge(seen).state, "blocked");
});

test("попытка отправки и статус отклика — всегда сбой", () => {
  assert.equal(judge(good({ blocked: [{ method: "POST", url: "https://hh.ru/applicant/vacancy_response/popup" }] })).state, "fail");
  assert.equal(judge(good({ statuses: 1 })).state, "fail");
  assert.equal(headline(judge(good({ statuses: 1 }))).title, "Остановлена попытка отправки");
  const other = good({ blocked: [{ method: "POST", url: "https://hh.ru/notices/mark_as_viewed" }] });
  assert.equal(judge(other).state, "ok");
  assert.match(report(judge(other), other, { at: "сегодня", version: "1" }), /mark_as_viewed/);
});

test("к hh.ru уходит только чтение", () => {
  assert.equal(isAllowed("GET", "https://hh.ru/search/vacancy"), true);
  assert.equal(isAllowed("POST", "https://hh.ru/anatskytics?a=1"), true);
  // hh.ru переводит на поддомен региона
  assert.equal(isAllowed("POST", "https://tver.hh.ru/anatskytics?a=1"), true);
  for (const url of ["https://hh.ru/applicant/vacancy_response/popup", "https://spb.hh.ru/applicant/vacancy_response/popup", "https://chatik.hh.ru/chatik/api/send", "https://hh.ru/api/flow", "https://hh.ru/x?u=https://sentry.hh.ru/"])
    assert.equal(isAllowed("POST", url), false, url);
});

test("заглушка: без токена — отказ, тексты чатов не хранятся", async () => {
  const seen = good({ chats: null });
  const backend = await startBackend(seen);
  try {
    assert.equal((await fetch(`${backend.url}/api/queue`)).status, 401);
    const chats = [{ text: "секрет", fromEmployer: true, state: null, history: [{}] }, { text: "секрет", fromEmployer: true, state: "DISCARD" }];
    await fetch(`${backend.url}/api/dialogs`, { method: "POST", headers: { "X-Api-Key": backend.token }, body: JSON.stringify({ chats }) });
    assert.deepEqual(seen.chats, { total: 2, waiting: 1, withHistory: 1 });
  } finally {
    backend.close();
  }
});

test("строки журнала, по которым судит отчёт, есть в расширении", () => {
  const root = new URL("../../extensions/hh/src/", import.meta.url);
  const source = readdirSync(root, { recursive: true }).filter((f) => f.endsWith(".ts")).map((f) => readFileSync(new URL(f.replace(/\\/g, "/"), root), "utf8")).join("\n");
  for (const [name, text] of Object.entries(MARKS)) assert.ok(source.includes(text), `${name}: «${text}» в extensions/hh/src нет`);
});
