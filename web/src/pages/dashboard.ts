// Сводка (#248, до неё — «Дашборд», #121): что ждёт решения, итоги и разбор за период. Числа — с сервера (GET /api/dashboard, администратору — ещё /api/dashboard/system), раскладка — dashboard-data.ts
import { api } from "../api/http";
import type { CollectState, Dashboard, Dialog, Search, Stats as StatusStats, SystemDashboard, Telegram } from "../api/types";
import { ago, date, plural } from "../format";
import { path } from "../router";
import { steady } from "../steady";
import { act, page, readOnly, scoped, session } from "../state";
import { attentionItems } from "./attention";
import { awaitsReply } from "./dialogs";
import { LLM_TASKS } from "./llm";
import { Agenda, Bars, Caption, Card, Chips, el, EmptyState, Figures, Funnel, Hero, Meter, Meta, nodes, Note, pct, Pill, RankList, SectionHead, Segmented, StackTable,
  type ChoiceOption } from "@hh-autoapplier/ui";
import { COMPETITION_SLICES, competitionRows, dayLabel, delta, funnelRows, headline, kicker, lead, PERIODS, savedPeriod, savePeriod, seriesBars, type CompetitionSlice } from "./dashboard-data";

export const AGGREGATORS: ChoiceOption<string>[] = [
  { value: "all", label: "Все" },
  { value: "hh", label: "hh.ru", color: "var(--src-hh)" },
  { value: "habr", label: "Хабр Карьера", color: "var(--src-habr)" },
  { value: "getmatch", label: "getmatch", color: "var(--src-getmatch)", disabled: true, title: "После подключения (#32)" },
];
// Слово без числа: число крупно стоит рядом
const many = (n: number, one: string, few: string, other: string) => plural(n, one, few, other).replace(/^\d+ /, "");

const state: { period: number; source: string; competition: CompetitionSlice } = { period: savedPeriod(), source: "hh", competition: "atApply" };

const load = (period: number, source: string) => api<Dashboard>(scoped(`/api/dashboard?period=${period}&source=${source}`));

// Система — только администратору и только по своим данным: при просмотре чужого профиля блок не нужен
const showSystem = () => session.me?.role === "Admin" && !readOnly();

export async function dashboard(): Promise<HTMLElement> {
  const [first, system, searchList, chats, collect, stats, manual, telegram] = await Promise.all([
    load(state.period, state.source),
    showSystem() ? api<SystemDashboard>(`/api/dashboard/system?period=${state.period}`).catch(() => null) : null,
    api<Search[]>(scoped("/api/searches")).catch(() => [] as Search[]),
    api<Dialog[]>(scoped("/api/dialogs?take=200")).catch(() => [] as Dialog[]),
    api<CollectState>("/api/collect/status").catch(() => null),
    api<StatusStats>(scoped("/api/stats")).catch(() => ({} as StatusStats)),
    api<StatusStats>(scoped("/api/stats?manual=true")).catch(() => ({} as StatusStats)),
    readOnly() ? null : api<Telegram>("/api/telegram").catch(() => null),
  ]);
  const root = el("div");
  // «Требует внимания» (#128) — от периода и агрегатора не зависит: что ждёт решения сейчас
  const openDialogs = chats.filter((m) => !m.handledAt && awaitsReply(m)).length;
  const lastCollect = collect?.current ? "идёт сбор" : collect?.last?.finishedAt ? `сбор ${date(collect.last.finishedAt)}` : null;
  const renders = page.renders;
  let sys = system;

  // Смена периода или агрегатора — новый запрос; ответ, пришедший после следующей смены или ухода со страницы, не рисуется
  let asked = 0;
  async function reload() {
    const mine = ++asked;
    // Прежние числа остаются до прихода новых: пустой каркас вдвое короче, и страница прыгала
    const body = root.querySelector(".dash-body");
    body?.setAttribute("aria-busy", "true");
    const [d, s] = await Promise.all([
      act(() => load(state.period, state.source)),
      showSystem() ? api<SystemDashboard>(`/api/dashboard/system?period=${state.period}`).catch(() => null) : null,
    ]);
    if (mine !== asked || renders !== page.renders) return;
    body?.removeAttribute("aria-busy");
    // Не загрузилось — причина в строке статуса, на экране прежние числа
    if (!d) return;
    sys = s;
    steady(root, () => draw(d));
  }

  function draw(d: Dashboard) {
    const t = d.totals;
    const bars = seriesBars(d);
    const sourceName = AGGREGATORS.find((a) => a.value === d.source)?.label ?? d.source;
    const searchRows = d.bySearch.map((r) => [r.name, r.collected, r.sent, r.answered, r.invited, r.interviews,
      el("span", { style: r.invited ? "color:var(--ok)" : "", textContent: `${pct(r.invited, r.sent)}%` })]);
    const synced = d.chats.syncedAt
      ? `чаты синхронизированы ${ago(d.chats.syncedAt)}`
      : "чаты ещё не синхронизировались";

    const links = d.chats.externalLinksPending ?? 0;
    const review = stats.Review ?? 0, own = manual.Queued ?? 0, failed = stats.Failed ?? 0;
    const agenda = [
      { value: review, label: many(review, "письмо проверить", "письма проверить", "писем проверить"), note: review ? "Робот сомневается или ждёт вашего слова" : "Все письма разобраны", link: "Начать проверку", href: path("review") },
      { value: openDialogs, label: many(openDialogs, "ответ компании", "ответа компаниям", "ответов компаниям"), note: openDialogs ? "Черновики готовы, осталось прочитать" : "Всем ответили", link: "Ответить", href: path("dialogs") },
      { value: own, label: "откликнуться самому", note: own ? "Робот не может отправить отклик за вас" : "Таких вакансий нет", link: "Открыть", href: path("vacancies", { view: "manual" }) },
      { value: failed, label: many(failed, "ошибка", "ошибки", "ошибок"), note: failed ? "Отклик не ушёл, можно повторить" : "Все отклики ушли", link: "Посмотреть", href: path("vacancies", { view: "failed" }) },
    ];
    // Остальное, что ждёт внимания: одной строкой под главными делами
    const shown = new Set(agenda.map((a) => a.href.split("?")[0] + (new URLSearchParams(a.href.split("?")[1]).get("view") ?? "")));
    const rest = attentionItems(stats, telegram, readOnly(), openDialogs, links, own)
      .filter((i) => !shown.has(i.href) && !/^(С ошибкой|Откликнуться самому)/.test(i.text));

    const todo = review + openDialogs + own + failed + links;
    root.replaceChildren(...nodes(
      Hero(kicker(), headline(todo, t.invited + t.interviews), lead(d), { value: todo }),
      Agenda(agenda, { label: "Ждёт вашего решения" }),
      rest.length ? el("p", { className: "attention-line" }, rest.map((i) => el("a", { href: i.href, title: i.link, textContent: i.text }))) : null,
      SectionHead(`Итоги за ${plural(d.period, "день", "дня", "дней")}`, Segmented(PERIODS.map((p) => ({ value: p as number, label: `${p} дн` })), state.period,
        (p) => { state.period = p; savePeriod(p); void reload(); }, { label: "Период" })),
      el("div", { className: "dash-body" },
        Figures([
          { value: t.collected, label: "найдено", icon: "search", ...delta(t.collected, t.prevCollected, d.period) },
          { value: t.sent, label: "отправлено", icon: "send", ...delta(t.sent, t.prevSent, d.period) },
          { value: t.rejected, label: many(t.rejected, "отказ", "отказа", "отказов"), icon: "minus", note: `${pct(t.rejected, t.sent)}% от отправленных` },
          { value: t.invited, label: many(t.invited, "приглашение", "приглашения", "приглашений"), icon: "star", note: `${pct(t.invited, t.sent)}% от отправленных` },
          { value: t.interviews, label: many(t.interviews, "собеседование", "собеседования", "собеседований"), icon: "calendar", ...delta(t.interviews, t.prevInterviews, d.period) },
        ]),
        SectionHead(bars.week ? "Отклики по неделям" : "Отклики по дням", `${t.sent} за ${plural(d.period, "день", "дня", "дней")}`),
        el("div", { className: "dash-bars" }, Bars(bars.items, {
          from: bars.from, to: d.series.points.length ? dayLabel(d.to) : "",
          legend: [{ label: "отправлено", color: "var(--bar)" }, { label: "ответили отказом", color: "var(--rej)" },
            { label: "приглашение и собеседование", color: "var(--ok)" }],
        })),
        SectionHead("Подробности", Chips(AGGREGATORS, state.source, (s) => { state.source = s; void reload(); }, { label: "Сайт" })),
        el("div", { className: "cols" },
          Card({}, Caption(`Воронка за ${d.period} дней · ${sourceName}`),
            Funnel(funnelRows(d), { max: d.funnel[0]?.count, note: "% — от предыдущего шага; приглашение, собеседование и отказ — от отправленных" })),
          Card({}, Caption("Почему отсеяно"),
            d.reasons.length ? RankList(d.reasons.map((r) => [r.reason, r.count])) : EmptyState("Отсеянных за период нет."))),
        Card({}, Caption(`По поискам · ${sourceName}`),
            searchRows.length
              ? StackTable([{ title: "Поиск" }, { title: "Собрано", num: true }, { title: "Отправлено", num: true }, { title: "Ответили", num: true },
                { title: "Приглашения", num: true }, { title: "Собеседования", num: true }, { title: "Конверсия", num: true }], searchRows)
              : EmptyState("За период ничего не собрано."),
            el("p", { className: "muted small", style: "margin:8px 0 0", textContent: `Поисков включено: ${searchList.filter((s) => s.enabled).length} из ${searchList.length}` })),
        CompetitionCard(d),
        Meta([synced, lastCollect, d.llm.limit ? `LLM сегодня ${d.llm.requests} из ${d.llm.limit}` : null]),
        Note("Ответы работодателей — на момент последней синхронизации чатов в расширении: время — по последнему новому сообщению."),
        sys ? SystemBlock(sys) : null)));
  }

  draw(first);
  return root;
}

// Конкуренция (#148): исходы откликов, отправленных за период, по числу откликов на вакансию.
// Переключатель меняет только таблицу — без запроса, все три разреза уже пришли с сервера
function CompetitionCard(d: Dashboard): HTMLElement {
  const body = el("div");
  const draw = () => {
    const rows = competitionRows(d, state.competition);
    body.replaceChildren(rows.length
      ? StackTable([{ title: "Откликов на вакансию" }, { title: "Отправлено", num: true }, { title: "Приглашение", num: true },
        { title: "Отказ", num: true }, { title: "Молчание", num: true }, { title: "В приглашение", num: true }],
      rows.map(([bucket, sent, invited, rejected, silent, share]) => [bucket, sent, invited, rejected, silent, `${share}%`]))
      : EmptyState("За период нет отправленных откликов."));
  };
  draw();
  return Card({}, Caption(`Конкуренция: исходы по числу откликов · ${d.period} дней`),
    Segmented(COMPETITION_SLICES.map((s) => ({ value: s.value as CompetitionSlice, label: s.label })), state.competition,
      (s) => { state.competition = s; draw(); }, { label: "Число откликов" }),
    body,
    el("p", { className: "muted small", style: "margin:8px 0 0",
      textContent: "Число откликов — из данных страницы hh.ru: при сборе — когда вакансию нашли, перед откликом — перед «Отправить», прирост — между ними. «нет данных» — отклики, отправленные до этого учёта." }));
}

// Блок «Система» (#121): сборка, сбор, LLM сервера, пользователи, уведомления
function SystemBlock(s: SystemDashboard): HTMLElement {
  const last = s.collection.last;
  const collect = s.collection.current
    ? `идёт: ${s.collection.current.search ?? ""}`.trim()
    : last ? `${date(last.finishedAt)} — новых ${last.added}, в очередь ${last.queued}${last.error ? `, ошибка: ${last.error}` : ""}` : "с запуска сервера не было";
  const req = s.llm.requests;
  const paused = s.llm.routes.filter((r) => r.connection.pausedUntil);
  const n = s.notifications;
  const users = s.users.map((u) => [
    el("span", {}, u.email, u.blocked ? Pill("заблокирован", { tone: "bad" }) : null),
    u.collected, u.sent, u.llmRequests, u.llmErrors,
    u.lastSentAt ? ago(u.lastSentAt) : "—", u.chatsSyncedAt ? ago(u.chatsSyncedAt) : "—"]);

  return el("section", { "aria-label": "Система" },
    el("h2", { textContent: "Система", style: "margin-top:var(--sp-4)" }),
    el("div", { className: "cols" },
      Card({}, Caption("Сервер"),
        Meta([`backend ${s.version.version}`, `коммит ${s.version.commit}`, `контракт API ${s.version.apiVersion}`, s.version.stage ?? null]),
        el("p", { className: "small", textContent: `Сбор: ${collect}` }),
        el("p", { className: "small", textContent: n.unsent
          ? `Неотправленных уведомлений: ${n.unsent}${n.failed ? `, со сбоем ${n.failed}` : ""}${n.oldestUnsentAt ? `, самое старое ${date(n.oldestUnsentAt)}` : ""}`
          : "Все уведомления отправлены" })),
      Card({}, Caption("LLM сервера за сутки"),
        el("p", { className: "small", textContent: `Запросов ${req.server}${req.limit ? ` из ${req.limit}` : ""}, ошибок за 24 ч ${s.llm.errors.total}` }),
        req.limit ? Meter(req.server, req.limit, { label: "Дневной лимит сервера", color: req.server >= req.limit ? "var(--bad)" : undefined }) : null,
        StackTable([{ title: "Задача" }, { title: "Модель" }, { title: "Вызовов", num: true }, { title: "Ошибок", num: true }],
          s.llm.routes.map((r) => [LLM_TASKS.find(([task]) => task === r.task)?.[1] ?? r.task, `${r.connection.name} · ${r.connection.model}`, r.calls, r.errors])),
        paused.length ? el("p", { className: "small", style: "color:var(--warn)", textContent: `На паузе: ${[...new Set(paused.map((r) => r.connection.name))].join(", ")}` }) : null)),
    Card({}, Caption(`Пользователи за ${s.period} дней`),
      users.length
        ? StackTable([{ title: "Пользователь" }, { title: "Собрано", num: true }, { title: "Отправлено", num: true }, { title: "LLM", num: true },
          { title: "Ошибок LLM", num: true }, { title: "Последний отклик" }, { title: "Чаты" }], users)
        : EmptyState("Пользователей нет.")));
}
