// Вакансии: виды-вкладки (В очереди · Отправлено · Приглашения · Отказы · Все), фильтры чипами и решения по вакансии
// вне ручной проверки. Всё состояние списка — в адресе (/vacancies?view=queued&search=…): ссылку можно открыть с телефона (#128)
import { api, post } from "../api/http";
import type { LetterRequest, LlmConnection, LlmProviders, Search, Vacancy } from "../api/types";
import { connectionState } from "./llm";
import { date, isManual, plural, responses, salary, sourcePill, SOURCES, STATUSES, vacancyRegions } from "../format";
import type { WatchView } from "../live-refresh";
import { companyLink } from "./organizations";
import { path, type Route } from "../router";
import { act, app, readOnly, scoped } from "../state";
import { ActionGroups, Actions, Button, Card, CardTop, Chips, Confirm, Disclosure, el, Facts, Filters, LinkButton, Menu, Meta, PageHead, Pill, Pre, Result, safeUrl, SplitRow, SplitView, StackTable, Tabs, Toast, ToggleChip, Toolbar, type Child } from "@hh-autoapplier/ui";
import { undoable } from "../undo";
import { liveField, liveVacancyList } from "./live-vacancy-list";

// Подключения LLM сервера — для «Оценить заново через» на карточках текущего списка
let connections: LlmConnection[] = [];
// Вакансия, открытая в подробностях: остальные карточки списка скрыты, но живут — с черновиком и итогом решения
let shownId: string | undefined;

// Виды списка: статус вида — фильтр запроса; «Все» — любой статус, остальные статусы выбираются чипами
export const VIEWS = [
  { id: "queued", label: "В очереди", status: "Queued" },
  // Вакансии не с hh.ru: расширение там не работает, отклик делает человек (#32)
  { id: "manual", label: "Откликнуться самому", status: "Queued" },
  { id: "applied", label: "Отправлено", status: "Applied" },
  { id: "invited", label: "Приглашения", status: "Invited" },
  { id: "interview", label: "Собеседования", status: "Interview" },
  { id: "rejected", label: "Отказы", status: "Rejected" },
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
    q: query.get("q")?.trim() || undefined, id: query.get("id") || undefined, source: (query.get("source") ?? "") in SOURCES ? query.get("source")! : undefined };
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
  const endpoint = scoped(`/api/vacancies?${vacancyApiQuery(f)}`);
  const load = (signal?: AbortSignal) => api<Vacancy[]>(endpoint, { signal, cache: "no-store" });
  const [searches, items, providers] = await Promise.all([
    api<Search[]>(scoped("/api/searches")),
    load(),
    // Подключения для «Оценить заново через» (#107); недоступен список — кнопки нет, остальное работает
    api<LlmProviders>("/api/llm/providers").catch(() => null),
  ]);
  connections = providers?.providers ?? [];
  // Смена вида и страницы — новая запись в истории («назад» возвращает), фильтры — на месте текущей
  const go = (next: Partial<VacancyFilter>, replace = true) => app.navigate(vacancyFilterPath({ ...f, skip: 0, id: undefined, ...next }), { replace });

  // Пока все поиски — только на hh.ru, лишней вкладки и фильтра нет
  const otherSites = f.view === "manual" || !!f.source || searches.some((s) => s.sources?.some((source) => source !== "hh"));
  const views = Tabs(VIEWS.filter((v) => v.id !== "manual" || otherSites).map((v) => ({ href: vacancyFilterPath({ ...f, view: v.id, status: "", skip: 0, id: undefined }), label: v.label, active: v.id === f.view })), { label: "Виды" });
  views.classList.add("views");
  const siteOptions = Object.entries(SOURCES).filter(([value]) => f.view !== "manual" || value !== "hh");
  const chips = Filters(
    f.view === "all" ? Chips([{ value: "", label: "любой" }, ...Object.entries(STATUSES).map(([value, label]) => ({ value, label }))], f.status,
      (status) => go({ status }), { label: "Статус" }) : null,
    searches.length ? Chips([{ value: "", label: "все" }, ...searches.map((s) => ({ value: s.name, label: s.name }))], f.search,
      (search) => go({ search }), { label: "Поиск" }) : null,
    // Выбирать не из чего — фильтра нет: в «Откликнуться самому» сайт пока один
    otherSites && f.view !== "queued" && (siteOptions.length > 1 || f.source) ? Chips([{ value: "", label: "все" }, ...siteOptions
      .map(([value, { name, color }]) => ({ value, label: name, color }))], f.source ?? "", (source) => go({ source: source || undefined }), { label: "Сайт" }) : null,
    // Текст из палитры: снять — чип «любой»
    f.q ? Chips([{ value: "", label: "любой" }, { value: f.q, label: `«${f.q}»` }], f.q, (q) => go({ q: q || undefined }), { label: "Текст" }) : null,
    ToggleChip("Показать скрытые", f.hidden, (hidden) => go({ hidden })));

  const pager = (count: number) => count || f.skip ? Toolbar([
    Button("← Назад", { disabled: f.skip === 0, onClick: () => go({ skip: Math.max(0, f.skip - VACANCY_PAGE) }, false) }),
    Button("Дальше →", { disabled: count < VACANCY_PAGE, onClick: () => go({ skip: f.skip + VACANCY_PAGE }, false) }),
    el("span", { className: "muted", textContent: count ? `${f.skip + 1}–${f.skip + count}` : "" }),
  ], { after: true }) : null;

  // Слева строки, справа карточка выбранной (#222). Карточки всех вакансий страницы остаются в узле, чтобы живое обновление
  // сохраняло черновики и итоги решений, как раньше; видна одна
  const list = el("div");
  const rows = el("div");
  let selected = f.id;
  let current = items;
  const link = (id?: string) => vacancyFilterPath({ ...f, id });
  const cards = () => [...list.querySelectorAll<HTMLElement>("[data-live-vacancy]")];
  const show = () => {
    // Карточка вне списка (черновик, решённая) тоже может быть открыта
    const ids = cards().map((card) => card.dataset.liveVacancy!);
    const found = selected !== undefined && ids.includes(selected);
    shownId = found ? selected : ids[0];
    split.classList.toggle("open", found);
    for (const card of cards()) card.hidden = card.dataset.liveVacancy !== shownId;
    for (const row of rows.children) {
      const id = (row as HTMLElement).dataset.row;
      if (id === shownId) row.setAttribute("aria-current", "true");
      else row.removeAttribute("aria-current");
      row.classList.toggle("decided", cards().some((card) => card.dataset.liveVacancy === id && card.classList.contains("decided")));
    }
  };
  let listTop = savedTop();
  const select = (id: string) => {
    const opening = !split.classList.contains("open");
    // Место в списке — в записи истории: вернуться к нему можно и «← К списку», и «Назад» браузера
    if (opening) history.replaceState({ listTop: window.scrollY }, "");
    listTop = opening ? window.scrollY : listTop;
    selected = id;
    // «Назад» браузера возвращает к списку: первое открытие — новая запись, переход между вакансиями — на месте
    app.navigate(link(id), { replace: !opening, render: false });
    show();
    split.querySelector(".split-detail")?.scrollTo?.({ top: 0 });
    if (narrow()) split.scrollIntoView?.({ block: "start" });
  };
  const back = () => {
    selected = undefined;
    app.navigate(link(), { replace: true, render: false });
    show();
    window.scrollTo(0, listTop);
  };
  const split = SplitView(rows, list, { label: "Список вакансий", back: "← К списку", onBack: back });
  const renderRows = () => {
    const focused = (document.activeElement as HTMLElement | null)?.dataset.row;
    const known = new Set(current.map((v) => v.id));
    // Черновик вышедшей из списка вакансии: строка остаётся, иначе к нему не вернуться
    const left = cards().filter((card) => !known.has(card.dataset.liveVacancy!)).map((card) => vacancyById.get(card.dataset.liveVacancy!)).filter((v) => v !== undefined);
    rows.replaceChildren(...[...current, ...left].map((v) => vacancyRow(v, link(v.id), () => select(v.id), f.view === "all")));
    if (focused) [...rows.children].find((row): row is HTMLElement => (row as HTMLElement).dataset.row === focused)?.focus({ preventScroll: true });
  };
  const vacancyById = new Map<string, Vacancy>();
  const update = liveVacancyList(list, vacancyCard, { empty: "Ничего нет." });
  const refresh = (fresh: Vacancy[]) => {
    const before = current.findIndex((v) => v.id === shownId);
    for (const v of fresh) vacancyById.set(v.id, v);
    current = fresh;
    const changed = update(fresh);
    // Открытая ушла из списка (отправлена, решена в другом месте) — на её месте следующая; на телефоне — снова список
    if (shownId && !cards().some((card) => card.dataset.liveVacancy === shownId)) selected = split.classList.contains("open") && narrow() ? undefined : fresh[Math.min(before, fresh.length - 1)]?.id;
    renderRows();
    show();
    return changed;
  };
  const pagination = el("div", {}, pager(items.length));
  refresh(items);
  // Решение и отмена меняют карточку — строка гаснет и возвращается вместе с ней
  new MutationObserver(() => { renderRows(); show(); }).observe(list, { subtree: true, childList: true, attributes: true, attributeFilter: ["class"] });
  let pageCount = items.length;
  watch(async (signal) => {
    const fresh = await load(signal);
    signal.throwIfAborted();
    const changed = refresh(fresh);
    if (fresh.length === pageCount) return changed;
    pageCount = fresh.length;
    const nextPager = pager(pageCount);
    if (nextPager) pagination.replaceChildren(nextPager);
    else pagination.replaceChildren();
    return true;
  });
  // Узел встаёт на страницу после возврата отсюда — прокрутка следующим кадром
  if (!f.id && listTop) requestAnimationFrame(() => window.scrollTo(0, listTop));
  return [PageHead("Вакансии"), views, chips, split, pagination];
}

const savedTop = () => (history.state as { listTop?: number } | null)?.listTop ?? 0;
const narrow = () => window.matchMedia?.("(max-width: 720px)").matches ?? false;
const score = (v: Vacancy) => v.llmScore ?? v.score;
const rejectionsText = (v: Vacancy) => v.employerRejections ? `отказывал ${plural(v.employerRejections.count, "раз", "раза", "раз")}` : null;

// В виде «Все» статусы разные — статус первым в строке
function vacancyRow(v: Vacancy, href: string, onSelect: () => void, withStatus: boolean): HTMLElement {
  const row = SplitRow({ href, title: v.title, score: score(v), flag: rejectionsText(v), meta: [withStatus && statusText(v, v.status), v.company, vacancyRegions(v), v.workFormat], aside: salary(v), onSelect });
  row.dataset.row = v.id;
  return row;
}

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

function vacancyActions(v: Vacancy, pill: HTMLElement): HTMLElement | null {
  if (readOnly()) return null;
  if (v.status === "Review") return Actions([el("a", { href: path("review"), textContent: "Решить в «Проверке» →" })]);

  const result = Result();
  // Итог на месте кнопок; карточка приглушается («решено»), статус в шапке — новый
  const finish = (text: string, status?: string) => {
    Card.decide(result);
    result.textContent = text;
    if (status) pill.textContent = statusText(v, status);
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
// Просьбы работодателя к письму (#72). Цитата — только для чтения: в письмо идёт лишь проверенное значение
const LETTER_REQUESTS: Record<string, string> = { Arithmetic: "Пример", Salary: "Зарплата", TestTask: "Тестовое", CodeWord: "Кодовое слово", Other: "Прочее" };

export function letterRequestLine(r: LetterRequest): HTMLElement {
  const state = r.closed ? (r.answer ? `закрыта: ${r.answer}` : "решено человеком") : (r.problem ?? `ответ: ${r.answer} — допишется к письму`);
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
  const pill = Pill(statusText(v, v.status));
  const onSite = responses(v);
  return Card({ as: "article", "data-live-vacancy": v.id, tabIndex: -1, hidden: shownId !== undefined && shownId !== v.id,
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
  vacancyActions(v, pill));
}
