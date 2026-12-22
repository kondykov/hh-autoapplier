// Выводы регулярного пробного прогона (#182): что собрал site-check.mjs → список проверок и отчёт. Без браузера и сети

// Строки журнала расширения, по которым видно исход. Текст — часть строки в extensions/hh/src: поменяли там — тест
// scripts/tests/site-check.test.mjs напомнит поменять здесь
export const MARKS = {
  ready: "готов к отправке",
  quick: "hh.ru отправил бы резюме сразу",
  unopened: "не удалось узнать, не отправит ли hh.ru отклик сам",
  noForm: "Форма отклика не появилась",
  noLetter: "Поле письма не найдено",
  noSubmit: 'Кнопка "Отправить" не найдена',
  inactive: 'Кнопка "Отправить" неактивна',
  survey: "Анкета без ответов",
  noPageData: "Проверка архива",
  noResponses: "нет данных",
  captcha: "Капча",
  captchaProbe: "просит капчу",
  signedOut: "Нет входа в hh.ru",
  limit: "дневной лимит откликов",
  chatsFailed: "Чаты hh.ru не получены",
  historyFailed: "Переписка с работодателями получена не вся",
};

const count = (journal, mark) => journal.filter((line) => line.includes(mark)).length;
const share = (items, test) => (items.length ? items.filter(test).length / items.length : 0);
const percent = (n) => `${Math.round(n * 100)}%`;

// Проверить дальше нельзя, и дело не в разметке
export const blockerIn = (journal) =>
  count(journal, MARKS.captcha) || count(journal, MARKS.captchaProbe) ? "hh.ru просит капчу" : count(journal, MARKS.signedOut) ? "нет входа в hh.ru" : count(journal, MARKS.limit) ? "дневной лимит откликов hh.ru" : null;

const SENDING = "Отправка";

// Запрос, который мог бы что-то отправить работодателю: предохранитель его не пропустил
const isSending = ({ url }) => /vacancy_response|negotiation|chatik/i.test(url);

/*
  seen: {
    blocker    причина, по которой проверить не вышло (нет входа, капча), или null
    links      вакансий на странице выдачи по ссылкам, без селекторов расширения
    cards      карточки, которые расширение отправило в /api/import
    journal    строки журнала расширения
    forms      снимки заполненных форм: { resume, letter }
    questionnaires  вопросы анкет, которые расширение отправило на сервер
    chats      { total, waiting, withHistory } или null — сбор не дошёл до сервера
    blocked    остановленные запросы к hh.ru: { method, url }
    statuses   сколько статусов откликов пришло на сервер-заглушку
    timedOut   очередь не закончила вовремя
  }
*/
export function judge(seen) {
  const { journal } = seen;
  const checks = [];
  const add = (name, state, detail) => checks.push({ name, state, detail });

  const sending = seen.blocked.filter(isSending);
  if (sending.length || seen.statuses)
    add(SENDING, "fail", [
      sending.length && `остановлено запросов на отправку: ${sending.length} (${sending.map((r) => `${r.method} ${r.url}`).join(", ")})`,
      seen.statuses && `расширение сообщило об отклике в пробном режиме: ${seen.statuses}`,
    ].filter(Boolean).join("; "));
  else add(SENDING, "ok", "расширение и страницы отправить отклик или сообщение не пытались");

  const blocker = seen.blocker ?? blockerIn(journal);

  if (seen.cards.length === 0) {
    if (seen.links > 0) add("Поиск вакансий", "fail", `на странице ${seen.links} вакансий, расширение не увидело ни одной`);
    else add("Поиск вакансий", blocker ? "skip" : "fail", "страница выдачи пустая или не открылась");
  } else {
    const company = share(seen.cards, (c) => c.company);
    // Описаний в выдаче может не быть вовсе (так отвечает hh.ru без входа, 2026-12-22): сервер берёт его со страницы вакансии
    const description = share(seen.cards, (c) => c.description);
    add("Поиск вакансий", company < 0.8 ? "fail" : "ok", `карточек ${seen.cards.length}, с компанией ${percent(company)}, с описанием ${percent(description)}`);
  }

  const ready = count(journal, MARKS.ready);
  const quick = count(journal, MARKS.quick);
  const surveys = seen.questionnaires.length;
  const unopened = count(journal, MARKS.unopened);
  const broken = [
    [unopened, "не узнать, есть ли форма"],
    [count(journal, MARKS.noForm), "форма не появилась"],
    [count(journal, MARKS.noSubmit), "нет кнопки «Отправить»"],
    [count(journal, MARKS.inactive), "кнопка «Отправить» неактивна"],
  ].filter(([n]) => n > 0).map(([n, what]) => `${what}: ${n}`);
  const opened = `заполнено ${ready}, с анкетой ${surveys}, без формы (не открывались) ${quick}`;
  if (broken.length) add("Форма отклика", "fail", `${broken.join(", ")}; ${opened}`);
  else if (ready > 0) add("Форма отклика", "ok", opened);
  else if (blocker) add("Форма отклика", "skip", blocker);
  else add("Форма отклика", "warn", `ни одна обычная форма не проверена: ${opened}`);

  if (ready > 0) {
    const letters = seen.forms.filter((f) => f.letter).length;
    const resumes = seen.forms.filter((f) => f.resume).length;
    // Одна форма без письма бывает и без поломки, все сразу — нет
    add("Письмо в форме", letters === 0 ? "fail" : letters < ready ? "warn" : "ok", `вставлено в ${letters} из ${ready}`);
    add("Резюме в форме", resumes === 0 ? "fail" : resumes < ready ? "warn" : "ok", `видно в ${resumes} из ${ready}`);
  }

  // Анкета на странице есть, а вопросов расширение не нашло — на сервер она не уходит
  const lost = Math.max(0, count(journal, MARKS.survey) - surveys);
  if (surveys + lost > 0) {
    const questions = seen.questionnaires.flat();
    const unread = questions.filter((q) => !q.question || q.type === "Unknown" || (["Radio", "Checkbox"].includes(q.type) && !q.options?.length));
    add("Анкета работодателя", unread.length || lost ? "fail" : "ok", `вопросов ${questions.length}, не прочитано ${unread.length}; анкет без единого вопроса ${lost}`);
  } else add("Анкета работодателя", "skip", "не встретилась");

  const pages = journal.filter((l) => l.includes("откликов на hh.ru —"));
  const failed = count(journal, MARKS.noPageData);
  if (pages.length + failed === 0) add("Страница вакансии", "skip", "не открывалась");
  else {
    const empty = count(pages, MARKS.noResponses);
    add("Страница вакансии", failed ? "fail" : empty ? "warn" : "ok", `прочитано ${pages.length}, без числа откликов ${empty}, не разобрано ${failed}`);
  }

  if (seen.chats) {
    const { total, waiting, withHistory } = seen.chats;
    const state = count(journal, MARKS.historyFailed) || (waiting > 0 && withHistory === 0) ? "fail" : total === 0 ? "warn" : "ok";
    add("Чаты", state, `прочитано ${total}, переписка — ${withHistory} из ${waiting}`);
  } else add("Чаты", blocker ? "skip" : "fail", blocker ?? (count(journal, MARKS.chatsFailed) ? "hh.ru не отдал список чатов" : "расширение не прочитало чаты"));

  if (seen.timedOut) add("Очередь", "fail", "расширение застряло на странице или не закончило за отведённое время");

  const state = checks.some((c) => c.state === "fail") ? "fail" : blocker ? "blocked" : checks.some((c) => c.state === "warn") ? "warn" : "ok";
  return { state, blocker, checks };
}

const TITLES = {
  ok: "Расширение работает со страницами hh.ru",
  warn: "Расширение работает, но есть замечания",
  fail: "Похоже, hh.ru поменял страницы",
  blocked: "Проверить не вышло",
};
const ICONS = { ok: "✓", warn: "!", fail: "✗", skip: "–" };

// Заголовок и строка для уведомления
export function headline({ state, blocker, checks }) {
  const about = state === "blocked" ? blocker : checks.filter((c) => c.state === state && state !== "ok").map((c) => c.name.toLowerCase()).join(", ");
  const sending = checks.some((c) => c.name === SENDING && c.state === "fail");
  return { title: sending ? "Остановлена попытка отправки" : TITLES[state], text: about || "все проверки прошли" };
}

export function report(result, seen, { at, version, snapshots = [] }) {
  const { title, text } = headline(result);
  const others = [...new Set(seen.blocked.filter((r) => !isSending(r)).map((r) => `${r.method} ${r.url}`))];
  return [
    `# ${title}`,
    "",
    `${at}, расширение ${version}. ${text[0].toUpperCase()}${text.slice(1)}.`,
    "",
    ...result.checks.map((c) => `- ${ICONS[c.state]} **${c.name}** — ${c.detail}`),
    ...(snapshots.length ? ["", "Снимки страниц со сбоем:", ...snapshots.map((f) => `- ${f}`)] : []),
    ...(others.length ? ["", "Другие остановленные запросы к hh.ru:", ...others.map((r) => `- ${r}`)] : []),
    "",
    "## Журнал расширения",
    "",
    "```",
    ...seen.journal,
    "```",
    "",
  ].join("\n");
}
