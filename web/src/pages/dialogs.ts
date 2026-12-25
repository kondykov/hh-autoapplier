// Ответы работодателей (#26): разбор LLM и черновик; ответ уходит в чат hh.ru только после подтверждения человеком (#48) — отправляет расширение. Фильтр — в адресе: /dialogs?filter=all
import { api, post } from "../api/http";
import type { Dialog, EmployerLink } from "../api/types";
import { date } from "../format";
import { path, type Route } from "../router";
import { act, app, readOnly, scoped } from "../state";
import { bindReviewKeys } from "./review-keys";
import { Badge, Button, Callout, Card, Disclosure, el, EmptyState, LinkButton, Icon, KeyHints, Meta, nodes, PageHead, Paper, Quote, Result, SplitRow, SplitView, Tabs, type Child, type Tone } from "@hh-autoapplier/ui";

const KINDS: Record<string, string> = { Invitation: "Приглашение", Question: "Вопрос", Rejection: "Отказ", Other: "Прочее" };
const KIND_TONES: Record<string, Tone> = { Invitation: "ok", Question: "warn", Rejection: "rej" };
const AUTO_REPLY: Record<string, string> = { Pending: "автоответ ждёт отправки", Sent: "автоответ отправлен", Unavailable: "автоответ невозможен" };

// Состояние отклика на hh.ru словами, а не кодом сайта
const HH_STATES: Record<string, string> = { RESPONSE: "отклик", INVITATION: "приглашение", INTERVIEW: "собеседование", DISCARD: "отказ" };

const REPLY: Record<string, string> = { Approved: "ответ ждёт отправки", Sending: "ответ отправляется", Sent: "ответ отправлен", Failed: "ответ не отправлен" };

// Ждёт решения: не отказ и ответ ещё не подтверждён
export const awaitsReply = (m: Dialog) => m.kind !== "Rejection" && m.replyState !== "Approved" && m.replyState !== "Sending";

// Счётчик раздела: сообщения без отказов и ссылки вне hh.ru, которые ждут действий (#185)
export const openDialogs = (messages: Dialog[], links: EmployerLink[]) =>
  messages.filter(awaitsReply).length + links.filter((link) => link.state === "Pending").length;

export async function dialogs(route: Route): Promise<Child> {
  const external = route.query.get("tab") === "external";
  const links = await api<EmployerLink[]>(scoped("/api/dialogs/external-links"));
  const pending = links.filter(link => link.state === "Pending");
  const tabs = Tabs([
    { href: path("dialogs"), label: "Сообщения", active: !external },
    { href: path("dialogs", { tab: "external" }), label: "Ссылки вне hh.ru", active: external, count: pending.length },
  ], { label: "Ответы работодателей" });
  tabs.classList.add("views");
  if (external) {
    const resolved = links.filter(link => link.state !== "Pending");
    return [
      // Заголовок той же высоты, что у «Сообщений»: вкладки при переключении стоят на месте
      PageHead("Ответы компаниям", `Ждут действий: ${pending.length}. Анкеты и тесты вне hh.ru робот не заполняет: откройте ссылку и отметьте, что сделали.`, el("div", { className: "keys" })), tabs,
      pending.length ? pending.map(externalLinkCard) : EmptyState("Анкет и тестов, которые ждут действий, нет."),
      resolved.length ? Disclosure(`Обработанные ссылки (${resolved.length})`, resolved.map(externalLinkCard)) : null,
    ];
  }

  const open = route.query.get("filter") !== "all";
  const items = (await api<Dialog[]>(scoped(`/api/dialogs?take=200${open ? "&handled=false" : ""}`))).filter((m) => !open || m.kind !== "Rejection");
  tabs.append(el("a", { href: path("dialogs", { filter: open ? "all" : null }), className: "tabs-aside", textContent: open ? "Показать все, с отказами" : "Только ждущие ответа" }));

  return [
    PageHead("Ответы компаниям", items.length ? `${open ? `Ждут ответа: ${items.filter(awaitsReply).length}` : `Всего: ${items.length}`}. Робот подготовил черновики, отправляется только подтверждённый вами текст.` : null,
      items.length && !readOnly() ? KeyHints([["J/K", "по списку"], ["A", "отправить"], ["X", "без ответа"]]) : undefined),
    tabs,
    items.length ? dialogSplit(items, route.query.get("id"), open)
      : EmptyState(open ? "Всем ответили. Когда компании напишут, робот подготовит черновики." : "Сообщений пока нет: нажмите «Синхронизировать чаты» в панели расширения.", { icon: "check" }),
    Disclosure("Как это работает", el("p", { className: "muted", textContent: "Сообщения из чатов hh.ru расширение забирает само, примерно раз в полчаса, или сразу по кнопке «Синхронизировать чаты». LLM разбирает приглашения и вопросы и предлагает ответ. Подтверждённый вами текст расширение само введёт в чат и отправит, пока открыт Chrome и в панели расширения выбран режим «Нажимаю сам» или «Авто». Отказы распознаются без LLM." })),
  ];
}

const firstLine = (text: string) => text.replace(/\s+/g, " ").trim().slice(0, 140);

// Список слева, переписка справа (#248). Карточки всех сообщений остаются в узле: правки в черновиках не теряются при переходе
function dialogSplit(items: Dialog[], id: string | null, open: boolean): HTMLElement {
  const rows = el("div");
  const list = el("div");
  const link = (chatId?: string) => path("dialogs", { filter: open ? null : "all", id: chatId });
  const cards = () => [...list.querySelectorAll<HTMLElement>("article")];
  const rowOf = (chatId: string) => [...rows.children].find((row): row is HTMLElement => (row as HTMLElement).dataset.row === chatId);
  let chosen = id !== null && items.some((m) => String(m.chatId) === id);
  let shown = chosen ? id! : String(items[0].chatId);

  const show = () => {
    node.classList.toggle("open", chosen);
    for (const card of cards()) {
      const own = card.dataset.chat!;
      card.hidden = own !== shown;
      const row = rowOf(own);
      if (own === shown) row?.setAttribute("aria-current", "true");
      else row?.removeAttribute("aria-current");
      row?.classList.toggle("decided", card.classList.contains("decided"));
    }
  };
  const select = (chatId: string) => {
    const opening = !chosen;
    chosen = true;
    shown = chatId;
    app.navigate(link(chatId), { replace: !opening, render: false });
    show();
    node.querySelector(".split-detail")?.scrollTo?.({ top: 0 });
    if (window.matchMedia?.("(max-width: 720px)").matches) node.scrollIntoView?.({ block: "start" });
  };
  const node = SplitView(rows, list, { label: "Сообщения", back: "← К списку", onBack: () => {
    chosen = false;
    app.navigate(link(), { replace: true, render: false });
    show();
  } });
  node.classList.add("talks");
  rows.append(...items.map((m) => {
    const row = SplitRow({ href: link(String(m.chatId)), title: m.company || m.title || "Чат без вакансии", meta: [firstLine(m.summary || m.text)],
      note: { text: `${(m.kind && KINDS[m.kind]) || "ждёт разбора"} · ${date(m.at)}` }, onSelect: () => select(String(m.chatId)) });
    row.dataset.row = String(m.chatId);
    return row;
  }));
  list.append(...items.map(dialogCard));
  // Решение меняет карточку или её класс — строка гаснет вместе с ней
  new MutationObserver(show).observe(list, { subtree: true, childList: true, attributes: true, attributeFilter: ["class"] });
  if (!readOnly()) bindReviewKeys({ root: node, cards, current: () => (chosen ? cards().find((card) => card.dataset.chat === shown) ?? null : null),
    select: (card) => { select(card.dataset.chat!); card.focus({ preventScroll: true }); },
    // Ответ ещё может не уйти (заглушка в тексте, ошибка сервера): карточка остаётся открытой, дальше — J
    next: () => {} });
  show();
  return node;
}

function externalLinkCard(link: EmployerLink): HTMLElement {
  const open = LinkButton("Открыть " + link.domain, link.url, { kind: "primary" });
  const decision = (label: string, value: "Complete" | "Dismiss" | "Remind") =>
    Button(label, { onClick: async () => {
      const endpoint = "/api/dialogs/" + link.chatId + "/external-links/" + encodeURIComponent(link.key);
      const done = await act(() => post<EmployerLink>(endpoint, { decision: value }));
      if (done) await app.render();
    } });
  const buttons = link.state === "Pending" && !readOnly()
    ? [decision("Заполнил", "Complete"), decision("Не буду", "Dismiss"),
      link.remindedAt ? null : decision("Напомнить завтра", "Remind")]
    : [];
  const state = link.state === "Completed" ? "Заполнено" : link.state === "Dismissed" ? "Пропущено" : null;
  return Card({ as: "article", title: link.title || "Чат без вакансии", href: "https://hh.ru/chat/" + link.chatId,
    actions: [open, ...buttons], decided: !!state },
  Meta([link.company, link.domain, link.dueAt ? "До " + date(link.dueAt) : null, state,
    link.state === "Pending" && link.remindAt ? "Напоминание " + date(link.remindAt) : null],
  { lead: Badge(link.kind === "Form" ? "Анкета" : "Тест", { tone: "warn" }) }),
  link.action ? Callout(link.action) : null,
  link.url.startsWith("http:") ? Callout("Ссылка открывается без HTTPS.") : null,
  Quote(link.quote));
}

function dialogCard(m: Dialog): HTMLElement {
  const chatUrl = `https://hh.ru/chat/${encodeURIComponent(m.chatId)}`;
  const rejection = m.kind === "Rejection";
  const waiting = m.replyState === "Approved";
  // Подтверждён или уже ушёл — текст не правится: в чат уходит ровно он
  const locked = waiting || m.replyState === "Sending" || m.replyState === "Sent";
  const reply = el("textarea", { value: m.reply ?? m.suggestedReply ?? "", readOnly: locked,
    placeholder: m.kind == null ? "LLM ещё не разобрала сообщение — обновите страницу через минуту." : "Черновика нет." });
  reply.id = `reply-${m.chatId}`;
  const result = Result();

  // Буфер обмена доступен не везде (http без localhost): тогда текст просто выделяется для Ctrl+C
  const copy = Button("Копировать и открыть чат", { icon: "copy", onClick: async () => {
    try {
      await navigator.clipboard.writeText(reply.value);
      result.textContent = "скопировано";
    } catch {
      reply.select();
      result.textContent = "выделено — скопируйте Ctrl+C";
    }
    window.open(chatUrl, "_blank", "noopener");
  } });
  // Карточка меняется на месте: правки в соседних не теряются
  const change = async (action: string, body?: unknown) => {
    const updated = await act(() => post<Dialog>(`/api/dialogs/${encodeURIComponent(m.chatId)}/${action}`, body));
    if (updated) card.replaceWith(dialogCard(updated));
  };
  const send = Button("Подтвердить и отправить", { kind: "primary", icon: "send", keys: "A", onClick: async () => {
    const stub = reply.value.match(/\[[^[\]\n]+\]/)?.[0];
    if (stub || !reply.value.trim()) {
      result.textContent = stub ? `замените заглушку ${stub}` : "напишите ответ";
      reply.focus();
      return;
    }
    await change("reply", { messageId: m.messageId, text: reply.value });
  } });
  const cancel = Button("Отменить отправку", { onClick: () => change("reply/cancel") });
  const done = Button("Обработано", { keys: "X", title: "Оставить без ответа", onClick: () => act(() => post(`/api/dialogs/${encodeURIComponent(m.chatId)}/handled`), () => {
    Card.decide(done);
    done.remove();
    result.textContent = "обработано";
    return `«${m.title}»: обработано`;
  }) });

  send.dataset.key = "approve";
  done.dataset.key = "decline";
  const edit = locked || readOnly() ? "Текст уже подтверждён" : "Черновик робота: можно править, [заглушки] замените";
  const buttons = [rejection ? null : copy, m.handledAt || locked || readOnly() ? null : done, rejection || readOnly() ? null : waiting ? cancel : locked ? null : send];
  const card = Card({ as: "article", "data-chat": String(m.chatId), tabIndex: -1, decided: !!m.handledAt, title: m.title || "Чат без вакансии", href: chatUrl },
    Meta([m.company, date(m.at), m.hhState && `на hh.ru: ${HH_STATES[m.hhState] ?? m.hhState}`, m.autoReply && AUTO_REPLY[m.autoReply], m.autoReplyError, m.replyState && REPLY[m.replyState], m.handledAt && "обработано"],
      { lead: Badge((m.kind && KINDS[m.kind]) || "ждёт разбора", { tone: m.kind ? KIND_TONES[m.kind] : undefined }) }),
    m.replyState === "Failed" && m.replyError ? Callout(`Ответ не отправлен: ${m.replyError}`) : null,
    Quote(m.text),
    m.summary ? el("p", { className: "summary" }, el("b", { textContent: "Коротко: " }), m.summary) : null,
    rejection ? null : Paper([Icon("pencil"), el("label", { for: reply.id, textContent: m.reply && !locked ? "Ваш ответ" : edit })], m.reply ? null : m.llmModel, reply),
    m.reply && m.suggestedReply && m.reply !== m.suggestedReply && !locked ? Disclosure("Черновик LLM", [Quote(m.suggestedReply)]) : null,
    el("div", { className: "decide" }, nodes(...buttons)), result);
  return card;
}
