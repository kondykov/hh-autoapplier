// Ответы работодателей (#26): разбор LLM и черновик; ответ уходит в чат hh.ru только после подтверждения человеком (#48) — отправляет расширение. Фильтр — в адресе: /dialogs?filter=all
import { api, post } from "../api/http";
import type { Dialog, EmployerLink } from "../api/types";
import { date, options } from "../format";
import { path, type Route } from "../router";
import { act, app, readOnly, scoped } from "../state";
import { Badge, Button, Callout, Card, Disclosure, el, EmptyState, Field, LinkButton, Meta, PageHead, Quote, Result, Tabs, Toolbar, type Child, type Tone } from "@hh-autoapplier/ui";

const KINDS: Record<string, string> = { Invitation: "Приглашение", Question: "Вопрос", Rejection: "Отказ", Other: "Прочее" };
const KIND_TONES: Record<string, Tone> = { Invitation: "ok", Question: "warn" };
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
      PageHead("Ответы работодателей"), tabs,
      pending.length ? pending.map(externalLinkCard) : EmptyState("Анкет и тестов, которые ждут действий, нет."),
      resolved.length ? Disclosure(`Обработанные ссылки (${resolved.length})`, resolved.map(externalLinkCard)) : null,
    ];
  }

  const open = route.query.get("filter") !== "all";
  const items = (await api<Dialog[]>(scoped(`/api/dialogs?take=200${open ? "&handled=false" : ""}`))).filter((m) => !open || m.kind !== "Rejection");
  const select = el("select", { "aria-label": "Какие сообщения показать" }, options([["open", "Необработанные, кроме отказов"], ["all", "Все"]]));
  select.value = open ? "open" : "all";
  select.onchange = () => app.navigate(path("dialogs", { filter: select.value === "all" ? "all" : null }));

  return [
    PageHead("Ответы работодателей", "Сообщения из чатов hh.ru расширение забирает само, примерно раз в полчаса, или сразу по кнопке «Синхронизировать чаты». LLM разбирает приглашения и вопросы и предлагает ответ. Подтверждённый вами текст расширение само введёт в чат и отправит, пока открыт Chrome и в панели расширения выбран режим «Нажимаю сам» или «Авто». Отказы распознаются без LLM."),
    tabs,
    Toolbar([select, el("span", { className: "muted", textContent: `Сообщений: ${items.length}` })]),
    items.length ? items.map(dialogCard)
      : EmptyState(open ? "Новых ответов работодателей нет." : "Сообщений пока нет: нажмите «Синхронизировать чаты» в панели расширения."),
  ];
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
  const copy = Button("Копировать и открыть чат", { onClick: async () => {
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
  const send = Button("Подтвердить и отправить", { kind: "primary", onClick: async () => {
    const stub = reply.value.match(/\[[^[\]\n]+\]/)?.[0];
    if (stub || !reply.value.trim()) {
      result.textContent = stub ? `замените заглушку ${stub}` : "напишите ответ";
      reply.focus();
      return;
    }
    await change("reply", { messageId: m.messageId, text: reply.value });
  } });
  const cancel = Button("Отменить отправку", { onClick: () => change("reply/cancel") });
  const done = Button("Обработано", { onClick: () => act(() => post(`/api/dialogs/${encodeURIComponent(m.chatId)}/handled`), () => {
    Card.decide(done);
    done.remove();
    result.textContent = "обработано";
    return `«${m.title}»: обработано`;
  }) });

  const card = Card({ as: "article", decided: !!m.handledAt, title: m.title || "Чат без вакансии", href: chatUrl,
    actions: [rejection || readOnly() ? null : waiting ? cancel : locked ? null : send, rejection ? null : copy, m.handledAt || locked || readOnly() ? null : done, result] },
  Meta([m.company, date(m.at), m.hhState && `на hh.ru: ${HH_STATES[m.hhState] ?? m.hhState}`, m.autoReply && AUTO_REPLY[m.autoReply], m.autoReplyError, m.replyState && REPLY[m.replyState], m.handledAt && "обработано"],
    { lead: Badge((m.kind && KINDS[m.kind]) || "ждёт разбора", { tone: m.kind ? KIND_TONES[m.kind] : undefined }) }),
  m.replyState === "Failed" && m.replyError ? Callout(`Ответ не отправлен: ${m.replyError}`) : null,
  m.summary ? Callout(m.summary) : null,
  Quote(m.text),
  rejection ? null : Field(m.reply ? "Ваш ответ" : m.llmModel ? `Черновик ответа (${m.llmModel}) — поправьте [заглушки] перед отправкой` : "Черновик ответа", reply, { stacked: true }),
  m.reply && m.suggestedReply && m.reply !== m.suggestedReply && !locked ? Disclosure("Черновик LLM", [Quote(m.suggestedReply)]) : null);
  return card;
}
