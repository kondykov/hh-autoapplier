// Вакансии: виды-вкладки (В очереди · Отправлено · Приглашения · Отказы · Все), фильтры чипами и решения по вакансии
// вне ручной проверки. Всё состояние списка — в адресе (/vacancies?view=queued&search=…): ссылку можно открыть с телефона (#128)
import { api, post } from "../api/http";
import type { LetterRequest, LlmConnection, LlmProviders, Search, Stats, Vacancy } from "../api/types";
import { connectionState } from "./llm";
import { date, isManual, responses, salary, sourceName, sourcePill, SOURCES, statusPill, STATUSES, STATUS_LOOK, vacancyRegions } from "../format";
import type { WatchView } from "../live-refresh";
import { companyLink } from "./organizations";
import { path, type Route } from "../router";
import { act, app, readOnly, scoped } from "../state";
import { ActionGroups, Actions, Board, Button, Card, CardTop, Chips, Confirm, Disclosure, el, Facts, Filters, FilterSelect, LinkButton, Menu, Meta, PageHead, Pill, Pre, Result, safeUrl, Segmented, StackTable, Tabs, Toast, ToggleChip, Toolbar, type Child } from "@hh-autoapplier/ui";
import { undoable } from "../undo";
import { liveField } from "./live-vacancy-list";
import { rejectionsText, vacancySplit } from "./vacancy-split";

// Подключения LLM сервера — для «Оценить заново через» на карточках текущего списка
let connections: LlmConnection[] = [];

// Виды списка: статус вида — фильтр запроса; «Все» — любой статус, остальные статусы выбираются чипами
export const VIEWS = [
  { id: "queued", label: "В очереди", status: "Queued" },
  // Вакансии не с hh.ru: расширение там не работает, отклик делает человек (#32)
  { id: "manual", label: "Откликнуться самому", status: "Queued" },
  { id: "applied", label: "Отправлено", status: "Applied" },
  { id: "invited", label: "Приглашения", status: "Invited" },
  { id: "interview", label: "Собеседования", status: "Interview" },
  { id: "rejected", label: "Отказы", status: "Rejected" },
  { id: "failed", label: "Ошибки", status: "Failed" },
  { id: "skipped", label: "Отложено", status: "Skipped" },
  { id: "all", label: "Все", status: "" },
] as const;
export type ViewId = (typeof VIEWS)[number]["id"];

export interface VacancyFilter {
  view: ViewId;
  // Статус в виде «Все» (пусто — любой)
  status: string;
  // Имя поиска (пусто — все)
  search: string;
  hidden: boolean;
  // Сайт вакансии (нет — все)
  source?: string;
  skip: number;
  // Текст в названии или компании (#141; переход из палитры Ctrl+K); нет — не ищем
  q?: string;
  // Доска по состояниям вместо таблицы (#248)
  board?: boolean;
  // Открытая вакансия (#222); нет — первая в списке, на телефоне — сам список
  id?: string;
}

export const VACANCY_PAGE = 50;
const isView = (id: string | null): id is ViewId => VIEWS.some((v) => v.id === id);

// Адрес → фильтр. Старые ссылки ?status=X (дашборд, «Требует внимания», #vacancies/X) — вид этого статуса или «Все» со статусом.
// Без параметров — «В очереди»; неизвестные значения отбрасываются
export function parseVacancyFilter(query: URLSearchParams): VacancyFilter {
  const raw = query.get("status") ?? "";
  const status = raw in STATUSES ? raw : "";
  const viewParam = query.get("view");
  const view: ViewId = isView(viewParam) ? viewParam : status ? (VIEWS.find((v) => v.status === status)?.id ?? "all") : "queued";
  const skip = Math.max(0, Math.floor(Number(query.get("skip")) || 0));
  return { view, status: view === "all" ? status : "", search: query.get("search") ?? "", hidden: ["1", "true"].includes(query.get("hidden") ?? ""), skip,
    q: query.get("q")?.trim() || undefined, id: query.get("id") || undefined, source: (query.get("source") ?? "") in SOURCES ? query.get("source")! : undefined,
    board: query.get("layout") === "board" || undefined };
}

// Фильтр → адрес раздела: только непустые части, статус — только в виде «Все»
export function vacancyFilterPath(f: VacancyFilter): string {
  const query = new URLSearchParams({ view: f.view });
  if (f.view === "all" && f.status) query.set("status", f.status);
  if (f.search) query.set("search", f.search);
  if (f.hidden) query.set("hidden", "1");
  if (f.source) query.set("source", f.source);
  if (f.q) query.set("q", f.q);
  if (f.skip > 0) query.set("skip", String(f.skip));
  if (f.board) query.set("layout", "board");
  if (f.id) query.set("id", f.id);
  return `/vacancies?${query}`;
}

// Фильтр → запрос к API
export function vacancyApiQuery(f: VacancyFilter, take = VACANCY_PAGE): URLSearchParams {
  const query = new URLSearchParams({ skip: String(f.skip), take: String(take) });
  const status = VIEWS.find((v) => v.id === f.view)?.status || f.status;
  if (status) query.set("status", status);
  if (f.view === "queued" || f.view === "manual") query.set("manual", String(f.view === "manual"));
  if (f.source) query.set("source", f.source);
  if (f.search) query.set("search", f.search);
  if (f.hidden) query.set("includeHidden", "true");
  if (f.q) query.set("q", f.q);
  return query;
}

export async function vacancies(route: Route, watch: WatchView): Promise<Child> {
  const f = parseVacancyFilter(route.query);
  // Из меню — без параметров: вид, который выбрали в прошлый раз
  if (!route.query.size && savedBoard()) f.board = true;
  const endpoint = scoped(`/api/vacancies?${vacancyApiQuery(f)}`);
  const load = (signal?: AbortSignal) => api<Vacancy[]>(endpoint, { signal, cache: "no-store" });
  const [searches, items, providers, stats, manual] = await Promise.all([
    api<Search[]>(scoped("/api/searches")),
    // У доски свои запросы: по одному на колонку
    f.board ? [] : load(),
    // Подключения для «Оценить заново через» (#107); недоступен список — кнопки нет, остальное работает
    api<LlmProviders>("/api/llm/providers").catch(() => null),
    api<Stats>(scoped("/api/stats")).catch(() => null),
    api<Stats>(scoped("/api/stats?manual=true")).catch(() => null),
  ]);
  connections = providers?.providers ?? [];
  // Смена вида и страницы — новая запись в истории («назад» возвращает), фильтры — на месте текущей
  const go = (next: Partial<VacancyFilter>, replace = true) => app.navigate(vacancyFilterPath({ ...f, skip: 0, id: undefined, ...next }), { replace, top: next.skip !== undefined });

  // Пока все поиски — только на hh.ru, лишней вкладки и фильтра нет
  const otherSites = f.view === "manual" || !!f.source || searches.some((s) => s.sources?.some((source) => source !== "hh"));
  const count = (id: ViewId): number | null => {
    if (!stats || !manual) return null;
    if (id === "all") return Object.values(stats).reduce((a, b) => a + (b ?? 0), 0);
    if (id === "manual") return manual.Queued ?? 0;
    const status = VIEWS.find((v) => v.id === id)!.status as keyof Stats;
    return (stats[status] ?? 0) - (id === "queued" ? manual.Queued ?? 0 : 0);
  };
  const views = Tabs(VIEWS.filter((v) => v.id !== "manual" || otherSites).map((v) => ({ href: vacancyFilterPath({ ...f, view: v.id, status: "", skip: 0, id: undefined }), label: v.label, active: v.id === f.view, total: count(v.id) })), { label: "Состояние" });
  views.classList.add("views");
  const siteOptions = Object.entries(SOURCES).filter(([value]) => f.view !== "manual" || value !== "hh");
  const chips = Filters(
    // Состояния со своей вкладкой в списке не повторяются; выбранное ссылкой — остаётся
    f.view === "all" ? FilterSelect("Состояние", [{ value: "", label: "любое" }, ...Object.entries(STATUSES)
      .filter(([value]) => value === f.status || !VIEWS.some((v) => v.status === value)).map(([value, label]) => ({ value, label }))], f.status, (status) => go({ status })) : null,
    searches.length ? FilterSelect("Поиск", [{ value: "", label: "все" }, ...searches.map((s) => ({ value: s.name, label: s.name }))], f.search,
      (search) => go({ search })) : null,
    // Выбирать не из чего — фильтра нет: в «Откликнуться самому» сайт пока один
    otherSites && f.view !== "queued" && (siteOptions.length > 1 || f.source) ? FilterSelect("Сайт", [{ value: "", label: "все" }, ...siteOptions
      .map(([value, { name }]) => ({ value, label: name }))], f.source ?? "", (source) => go({ source: source || undefined })) : null,
    // Текст из палитры: снять — чип «любой»
    f.q ? Chips([{ value: "", label: "любой" }, { value: f.q, label: `«${f.q}»` }], f.q, (q) => go({ q: q || undefined }), { label: "Текст" }) : null,
    ToggleChip("Показать скрытые", f.hidden, (hidden) => go({ hidden })));

  const find = el("input", { type: "search", value: f.q ?? "", placeholder: "Название или компания", "aria-label": "Поиск по вакансиям" });
  // Поиск по Enter и по крестику поля: каждое нажатие — запрос к серверу
  find.onchange = () => { if (find.value.trim() !== (f.q ?? "")) go({ q: find.value.trim() || undefined }); };
  const head = PageHead("Вакансии", null, el("div", { className: "vac-tools" }, find,
    Segmented([{ value: false, label: "Таблица", icon: "table" }, { value: true, label: "Доска", icon: "board" }], !!f.board,
      (board) => { saveLayout(board); go({ board: board || undefined }, false); }, { label: "Вид списка" })));
  if (f.board) return [head, chips, await board(f, otherSites, count, watch)];

  const pager = (count: number) => count || f.skip ? Toolbar([
    Button("← Назад", { disabled: f.skip === 0, onClick: () => go({ skip: Math.max(0, f.skip - VACANCY_PAGE) }, false) }),
    Button("Дальше →", { disabled: count < VACANCY_PAGE, onClick: () => go({ skip: f.skip + VACANCY_PAGE }, false) }),
    el("span", { className: "muted", textContent: count ? `${f.skip + 1}–${f.skip + count}` : "" }),
  ], { after: true }) : null;

  // В виде «Все» статусы разные — статус первым в строке
  const split = vacancySplit({ id: f.id, link: (id) => vacancyFilterPath({ ...f, id }), card: vacancyCard, score, empty: "Ничего нет.", table: true,
    lead: (v) => f.view === "all" && statusText(v, v.status) });
  split.update(items);
  const pagination = el("div", {}, pager(items.length));
  let pageCount = items.length;
  watch(async (signal) => {
    const fresh = await load(signal);
    signal.throwIfAborted();
    const changed = split.update(fresh);
    if (fresh.length === pageCount) return changed;
    pageCount = fresh.length;
    const nextPager = pager(pageCount);
    if (nextPager) pagination.replaceChildren(nextPager);
    else pagination.replaceChildren();
    return true;
  });
  return [head, views, chips, split.node, pagination];
}

// Вид помнит браузер: «Вакансии» из меню открываются доской, если её выбрали в прошлый раз
function saveLayout(board: boolean): void {
  try {
    if (board) localStorage.setItem("vacancyLayout", "board");
    else localStorage.removeItem("vacancyLayout");
  } catch { /* хранилище недоступно: вид — только в адресе */ }
}
export function savedBoard(): boolean {
  try { return localStorage.getItem("vacancyLayout") === "board"; } catch { return false; }
}

// ── Доска (#248): колонка на состояние, справа — выбранная вакансия ───
const BOARD_VIEWS: ViewId[] = ["queued", "manual", "applied", "invited", "interview", "rejected", "failed"];
const BOARD_TAKE = 30;

async function board(f: VacancyFilter, otherSites: boolean, count: (id: ViewId) => number | null, watch: WatchView): Promise<HTMLElement> {
  const views = BOARD_VIEWS.filter((id) => id !== "manual" || otherSites);
  const load = (signal?: AbortSignal) => Promise.all(views.map((view) =>
    api<Vacancy[]>(scoped(`/api/vacancies?${vacancyApiQuery({ ...f, view, status: "", skip: 0 }, BOARD_TAKE)}`), { signal, cache: "no-store" })));
  let columns = await load();
  let version = JSON.stringify(columns);
  let selected = f.id;
  const filtered = !!(f.q || f.search || f.source || f.hidden);
  const root = el("div", { className: "board-page" });
  const detail = el("div", { className: "board-detail" });
  const link = (id?: string) => vacancyFilterPath({ ...f, id });

  const drawBoard = () => {
    const old = root.querySelector<HTMLElement>(".board");
    // Прокрутка читается до замены узла: у снятого она нулевая
    const left = old?.scrollLeft ?? 0;
    const tops = [...root.querySelectorAll(".board-cards")].map((c) => c.scrollTop);
    const next = Board(views.map((view, i) => ({
      title: VIEWS.find((v) => v.id === view)!.label, icon: view === "manual" ? "hand" as const : STATUS_LOOK[VIEWS.find((v) => v.id === view)!.status].icon,
      // С фильтром общего числа нет: сервер его не отдаёт
      total: Math.max(filtered ? 0 : count(view) ?? 0, columns[i].length), all: vacancyFilterPath({ ...f, view, board: undefined, id: undefined }),
      cards: columns[i].map((v) => ({ href: link(v.id), title: v.title, score: score(v), active: v.id === selected,
        lines: [[v.company, vacancyRegions(v)].filter(Boolean).join(" · "), [salary(v), sourceName(v)].filter(Boolean).join(" · ")], onSelect: () => select(v.id) })),
    })), { label: "Вакансии по состояниям" });
    if (old) old.replaceWith(next); else root.prepend(next);
    next.scrollLeft = left;
    root.querySelectorAll(".board-cards").forEach((c, i) => { c.scrollTop = tops[i] ?? 0; });
  };
  const drawDetail = () => {
    const v = columns.flat().find((x) => x.id === selected);
    root.classList.toggle("open", !!v);
    detail.replaceChildren(...(v ? [Button("Закрыть", { icon: "x", size: "sm", onClick: () => select(undefined) }), vacancyCard(v)] : []));
  };
  const select = (id: string | undefined) => {
    selected = id;
    app.navigate(link(id), { replace: true, render: false });
    drawBoard();
    drawDetail();
    if (id && window.matchMedia?.("(max-width: 1100px)").matches) detail.scrollIntoView?.({ block: "start" });
  };
  drawBoard();
  root.append(detail);
  drawDetail();

  watch(async (signal) => {
    const fresh = await load(signal);
    signal.throwIfAborted();
    const next = JSON.stringify(fresh);
    if (next === version) return false;
    // Открытую карточку не перерисовываем, пока в ней идёт действие или набран текст
    const before = JSON.stringify(columns.flat().find((v) => v.id === selected));
    version = next;
    columns = fresh;
    drawBoard();
    const typed = [...detail.querySelectorAll("input")].some((input) => input.value) || detail.querySelector('[aria-busy="true"]');
    if (!typed && JSON.stringify(columns.flat().find((v) => v.id === selected)) !== before) drawDetail();
    return true;
  });
  return root;
}

const score = (v: Vacancy) => v.llmScore ?? v.score;

// Решения по вакансии вне ручной проверки: пропущенную или упавшую — снова в очередь, ожидающую — пропустить (забыть).
// Обратимые (#128) — сразу и с «Отменить» в тосте: скрыть ↔ вернуть, пропустить из очереди ↔ в очередь, пропущенную в очередь ↔ снова пропустить.
// Без обратного в API — тост без отмены: из «ошибки» в очередь (вернуть «ошибку» нельзя), пропуск ожидающей оценки (вернётся в очередь, а не на оценку)
const REQUEUE = ["Skipped", "Failed"];
const SKIPPABLE = ["Queued", "Pending", "Questionnaire", "New"];
export const vacancyPath = (v: Vacancy, action: string) => `/api/vacancies/${encodeURIComponent(v.id)}/${action}`;

// «В очереди» — то, что отправит расширение; на других сайтах вакансия ждёт человека
const statusText = (v: Vacancy, status: string) => status === "Queued" && isManual(v) ? "ждёт вашего отклика" : STATUSES[status] ?? status;

// Отклик на сайте, где расширение не работает (#32): письмо — в буфер, сайт — в новой вкладке, потом отметка
function manualActions(v: Vacancy, onApplied: () => string): Child[] {
  // Кнопка на месте и без письма: ряд у всех карточек одинаковый, о письме сказано строкой выше
  const copy = Button("Скопировать письмо", { icon: "copy", disabled: !v.coverLetter, onClick: async () => {
    try {
      await navigator.clipboard.writeText(v.coverLetter ?? "");
      Toast("Письмо скопировано", { tone: "ok" });
    } catch {
      // Буфер обмена недоступен (http без localhost): письмо раскрывается и выделяется для Ctrl+C
      const letter = copy.closest(".card")?.querySelector<HTMLElement>("[data-letter]");
      const details = letter?.closest("details");
      if (details) details.open = true;
      if (letter) getSelection()?.selectAllChildren(letter);
      Toast("Письмо выделено — скопируйте Ctrl+C");
    }
  } });
  const applied = Button("Я откликнулся", { onClick: async () => {
    if (!await Confirm({ title: "Отметить отклик отправленным?", text: `«${v.title}» перейдёт в «Отправлено». Вернуть нельзя.`, confirm: "Я откликнулся" })) return;
    return act(() => post(vacancyPath(v, "status"), { status: "Applied" }), onApplied);
  } });
  return [LinkButton("Открыть вакансию", v.url, { kind: "primary" }), copy, applied];
}

function vacancyActions(v: Vacancy, pill: { set: (status: string) => void }): HTMLElement | null {
  if (readOnly()) return null;
  if (v.status === "Review") return Actions([el("a", { href: path("review"), textContent: "Решить в «Письмах» →" })]);

  const result = Result();
  // Итог на месте кнопок; карточка приглушается («решено»), статус в шапке — новый
  const finish = (text: string, status?: string) => {
    Card.decide(result);
    result.textContent = text;
    if (status) pill.set(status);
    return `«${v.title}»: ${status ? statusText(v, status) : text}`;
  };
  // После отмены — карточка как была (до решения)
  const restore = () => result.closest(".card")?.replaceWith(vacancyCard(v));
  // Без обратного действия — тот же итог, тост без «Отменить»
  const once = (run: () => Promise<unknown>, done: () => string) => act(run).then((r) => { if (r !== undefined) Toast(done(), { tone: "ok" }); });
  const undoTo = (text: string) => `«${v.title}»: ${text}`;

  if (v.hiddenAt) {
    const unhide = Button("Вернуть", { onClick: () => undoable(() => post(vacancyPath(v, "unhide")), {
      done: () => { unhide.remove(); return finish("возвращена в список"); },
      undo: () => post(vacancyPath(v, "hide")), undone: undoTo("снова скрыта"), onUndone: restore }) });
    return Actions([unhide, result]);
  }

  if (REQUEUE.includes(v.status)) {
    // Оценить заново и скрыть — только отсеянные: у Failed отклик мог уйти на hh.ru
    const clear = () => [requeue, reevaluate, through, hide].forEach((b) => b?.remove());
    const requeue = Button("В очередь", { kind: "primary", onClick: () => {
      const run = () => post(vacancyPath(v, "status"), { status: "Queued" });
      const done = () => { clear(); return finish(statusText(v, "Queued"), "Queued"); };
      if (v.status !== "Skipped") return once(run, done);
      return undoable(run, { done, undo: () => post(vacancyPath(v, "status"), { status: "Skipped", reason: v.statusReason ?? "пропущено вручную" }),
        undone: undoTo("снова пропущена"), onUndone: restore });
    } });
    const reevaluated = (r: Vacancy) => {
      clear();
      // Вакансия в архиве или её страницы нет (#147): сервер не оценивал её заново
      const gone = r.statusReason === "вакансия в архиве" || r.statusReason === "вакансия недоступна";
      return finish(r.status === "Skipped" ? `${gone ? "не оценивалась" : "снова отсеяна"}: ${r.statusReason ?? ""}` : STATUSES[r.status], r.status);
    };
    const reevaluate = v.dismissed ? Button("Оценить заново", {
      onClick: () => act(() => post<Vacancy>(vacancyPath(v, "reevaluate")), reevaluated) }) : null;
    // Разовый прогон другой моделью (#107): оценка сразу выбранным подключением, настройка «Мои модели» не меняется
    const through = v.dismissed && connections.length ? Menu("Оценить заново через", connections.map((c) => ({
      label: `${c.name} · ${c.model}${c.available ? "" : ` — ${connectionState(c)}`}`,
      onClick: () => act(() => post<Vacancy>(`${vacancyPath(v, "reevaluate")}?provider=${encodeURIComponent(c.name)}`), reevaluated),
    })), { label: "Оценить заново через подключение", align: "start", button: true }) : null;
    const hide = v.dismissed ? Button("Скрыть", { onClick: () => undoable(() => post(vacancyPath(v, "hide")), {
      done: () => { clear(); return finish("скрыта"); },
      undo: () => post(vacancyPath(v, "unhide")), undone: undoTo("возвращена"), onUndone: restore }) }) : null;
    return Actions([requeue, reevaluate, through, hide, result]);
  }

  if (SKIPPABLE.includes(v.status)) {
    const reason = el("input", { placeholder: "Причина (необязательно)", "aria-label": "Причина пропуска" });
    liveField(reason, "reason");
    // Решено: кнопок нет, остаётся итог
    const close = (text: string, status: string) => { row.replaceChildren(result); return finish(text, status); };
    const skip = Button("Пропустить", { kind: "danger", onClick: () => {
      const run = () => post(vacancyPath(v, "status"),
        { status: "Skipped", reason: reason.value.trim() ? `пропущено вручную: ${reason.value.trim()}` : "пропущено вручную" });
      const done = () => close("пропущена", "Skipped");
      if (v.status !== "Queued") return once(run, done);
      return undoable(run, { done, undo: () => post(vacancyPath(v, "status"), { status: "Queued" }), undone: undoTo("снова в очереди"), onUndone: restore });
    } });
    // Причину спрашиваем после «Пропустить…» (#222); черновик причины после живого обновления открывает её снова
    const cancel = Button("Отмена", { onClick: () => { reason.value = ""; ask(false); open.focus(); } });
    const open = Button("Пропустить…", { kind: "danger", onClick: () => { ask(true); reason.focus(); } });
    const ask = (on: boolean) => { open.hidden = on; [reason, skip, cancel].forEach((node) => { node.hidden = !on; }); };
    reason.addEventListener("change", () => { if (reason.value) ask(true); });
    reason.addEventListener("keydown", (e) => {
      if (e.key === "Enter") skip.click();
      if (e.key === "Escape") cancel.click();
    });
    ask(false);
    const row = v.status === "Queued" && isManual(v)
      ? ActionGroups(manualActions(v, () => close("отклик отмечен", "Applied")), [open, reason, skip, cancel, result])
      : Actions([open, reason, skip, cancel, result]);
    return row;
  }
  return null;
}
// Просьбы работодателя к письму (#72). Цитата — только для чтения: в письмо идёт проверенное значение или ответ LLM по фактам профиля (#249)
const LETTER_REQUESTS: Record<string, string> = { Arithmetic: "Пример", Salary: "Зарплата", TestTask: "Тестовое", CodeWord: "Кодовое слово", Other: "Прочее" };

export function letterRequestLine(r: LetterRequest): HTMLElement {
  // Ответ LLM на прочую просьбу — целый абзац: он уже в письме, здесь не повторяется
  const written = r.type === "Other" ? "ответ LLM в письме, проверьте его" : `в письме: ${r.answer}`;
  const state = r.closed ? (r.answer ? written : "решено человеком") : (r.problem ?? `ответ: ${r.answer} — допишется к письму`);
  return el("div", { className: "reason" }, el("b", { textContent: LETTER_REQUESTS[r.type] ?? r.type }), r.text ? ` — ${r.text}` : "", el("br"), state);
}

export function letterRequestsBlock(v: Vacancy): HTMLElement | null {
  if (v.letterRequestsState === "Failed") return el("div", { className: "reason", textContent: "Просьбы работодателя к письму разобрать не удалось: прочитайте вакансию и напишите письмо сами." });
  return v.letterRequests?.length ? Disclosure(`Просьбы к письму (${v.letterRequests.length})`, v.letterRequests.map(letterRequestLine), { open: v.letterRequestsState === "Found" }) : null;
}

// Прежние отказы работодателя по другим вакансиям (#91): метка в шапке и список под ней. Только справка, на отбор не влияет
export function rejectionsPill(v: Vacancy): HTMLElement | null {
  const r = v.employerRejections;
  return r ? Pill(rejectionsText(v)!,
    { tone: "warn", title: `Отказы этого работодателя по другим вакансиям, последний — ${date(r.lastAt)}. Работодатель определяется по названию` }) : null;
}

export function rejectionsBlock(v: Vacancy): HTMLElement | null {
  const r = v.employerRejections;
  if (!r) return null;
  return Disclosure(`Отказы этого работодателя (${r.count})`, [
    StackTable([{ title: "Когда" }, { title: "Вакансия" }, { title: "Резюме" }, { title: "Вид" }], r.items.map((i) => [
      date(i.at),
      i.url ? el("a", { href: safeUrl(i.url), target: "_blank", rel: "noopener", textContent: i.title || "вакансия" }) : i.title,
      i.resume ?? "", i.kind === "Chat" ? "текстом в чате" : "отказ на hh.ru"])),
    r.count > r.items.length ? Meta(`Показаны последние ${r.items.length}`) : null]);
}

function letterText(letter: string): HTMLElement {
  const node = Pre(letter);
  node.dataset.letter = "";
  return node;
}

function vacancyCard(v: Vacancy): HTMLElement {
  let pill = statusPill(v.status, isManual(v));
  const setPill = (status: string) => {
    const next = statusPill(status, isManual(v));
    pill.replaceWith(next);
    pill = next;
  };
  const onSite = responses(v);
  return Card({ as: "article", "data-live-vacancy": v.id, tabIndex: -1,
    head: CardTop({ score: score(v), sub: [v.company, vacancyRegions(v)].filter(Boolean).join(" · "), aside: salary(v) ?? "зарплата не указана",
      title: el("h2", {}, el("a", { href: safeUrl(v.url), target: "_blank", rel: "noopener", textContent: v.title, title: "Открыть вакансию" })),
      pills: [pill, sourcePill(v), rejectionsPill(v), v.hiddenAt ? Pill("скрыта") : null, v.vacancyArchived ? Pill("в архиве") : null] }) },
  // Вакансия общая: даты — когда её нашли впервые и когда она встретилась в сборе или импорте последний раз (#70)
  Facts([["Формат", v.workFormat], ["Опыт", v.workExperience], onSite && ["Откликов", onSite.text, onSite.title], ["Резюме", v.resumeProfile], ["Поиск", v.searchName],
    ["Отклик", v.appliedAt && date(v.appliedAt)], ["Найдена", v.collectedAt && date(v.collectedAt)], ["Встречалась", v.lastSeenAt && date(v.lastSeenAt)]]),
  companyLink(v.company),
  v.statusReason || v.llmReason ? el("div", { className: "reason", textContent: v.statusReason ?? v.llmReason }) : null,
  rejectionsBlock(v),
  letterRequestsBlock(v),
  v.coverLetter ? Disclosure("Письмо", letterText(v.coverLetter), { open: true })
    : v.status === "Queued" && isManual(v) ? Meta("письма пока нет") : null,
  v.history?.length ? Disclosure(`История (${v.history.length})`,
    StackTable([{ title: "Когда" }, { title: "Статус" }, { title: "Причина" }], v.history.map((h) => [date(h.at), STATUSES[h.to] ?? h.to, h.reason ?? ""]))) : null,
  vacancyActions(v, { set: setPill }));
}
