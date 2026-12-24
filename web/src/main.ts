// Единый веб-интерфейс (#46, на TS — #130): разделы по пути адреса (History API) поверх того же API, что у расширения.
// Вход — пароль, дальше cookie. Разметка — компонентами UI kit (packages/ui, #129); данные с hh.ru и от LLM — только текстом
import "./styles.css";
import icons from "@hh-autoapplier/ui/icons.svg";
import { api, apiChanges, post, ServerUnreachable, Unauthorized } from "./api/http";
import type { Dialog, EmployerLink, LlmOverview, Me, Stats, User, Vacancy } from "./api/types";
import { llmAlert, paletteGroups, vacancySource, visibleSections, type Section } from "./commands";
import { startLiveRefresh, type RefreshView, type WatchView } from "./live-refresh";
import { openFromPush } from "./open-from-push";
import { account } from "./pages/account";
import { candidate } from "./pages/candidate";
import { dashboard } from "./pages/dashboard";
import { dialogs, openDialogs } from "./pages/dialogs";
import { kit } from "./pages/kit";
import { llm } from "./pages/llm";
import { organizations } from "./pages/organizations";
import { overview } from "./pages/overview";
import { review } from "./pages/review";
import { searches } from "./pages/searches";
import { system } from "./pages/system";
import { vacancies } from "./pages/vacancies";
import { isAppLink, legacyHashPath, parseRoute, path, renamedPath, type Route, type RouteName } from "./router";
import { act, app, page, scoped, session, setStatus } from "./state";
import { watchNav } from "./fit-nav";
import { steady, usedControl } from "./steady";
import { cycleTheme, initThemeButton, themeLabel } from "./theme";
import { Alert, Button, Callout, Caption, Card, CommandPalette, Count, el, Icon, Menu, MenuItems, nodes, SearchButton, injectIcons, Sheet, SheetLinks, TabBar, Tabs, type Child,
  type MenuElement, type MenuEntry, type NavAlert, type NavItem, type PaletteElement, Skeleton } from "@hh-autoapplier/ui";

// Спрайт — в самой странице: внешний файл браузер подставляет с задержкой, и при каждой перерисовке значки мигают
injectIcons(document, icons);

const byId = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
const view = byId<HTMLElement>("view");
const status = byId<HTMLElement>("status");
const loginForm = byId<HTMLFormElement>("login");
const nav = byId<HTMLElement>("nav");
const tabbar = byId<HTMLElement>("tabbar");
const viewAs = byId<HTMLSelectElement>("view-as");

const routes: Record<RouteName, (route: Route, watch: WatchView) => Promise<Child>> = { dashboard, overview, vacancies, organizations, review, dialogs, searches, candidate, account, system, llm, kit };

const counts = { review: 0, dialogs: 0 };
// «!» у LLM (#128) — по «Требует внимания» обзора LLM
let alerts: Partial<Record<RouteName, NavAlert | null>> = {};
const more = Sheet([], { label: "Ещё разделы" });
more.id = "more";
document.body.append(more);

// Ряд вкладок, который не помещается, прокручивается вбок: текущая вкладка должна быть видна сразу
function revealTab(row: HTMLElement | null) {
  const current = row?.querySelector<HTMLElement>("a.active");
  if (row && current && row.scrollWidth > row.clientWidth)
    row.scrollLeft += current.getBoundingClientRect().left - row.getBoundingClientRect().left - 40;
  if (row && current && row.scrollHeight > row.clientHeight) current.scrollIntoView({ block: "nearest" });
}

function buildNav(route: RouteName) {
  const visible = visibleSections(session.me?.role === "Admin");
  const item = (s: Section): NavItem => ({ href: path(s.route), label: s.title, icon: s.icon, active: s.route === route,
    count: s.count ? counts[s.count] : 0, alert: alerts[s.route] });
  const second = Tabs(visible.filter((s) => s.second).map(item), { label: "Другие разделы" });
  second.classList.add("second");
  nav.replaceChildren(Tabs(visible.filter((s) => !s.second).map(item)), second);
  // Узкий компьютер: ряд разделов прокручивается — активный держим в виду
  revealTab(nav);
  const rest = visible.filter((s) => !s.tab);
  // Знак «!» раздела из «Ещё» (LLM) — и на самой кнопке «Ещё»
  const moreAlert = rest.map((s) => alerts[s.route]).find(Boolean);
  const moreButton = el("button", { type: "button", className: rest.some((s) => s.route === route) ? "active" : "", "aria-label": "Ещё разделы" }, Icon("more"), "Ещё", Alert(moreAlert));
  moreButton.onclick = (e) => { e.stopPropagation(); more.toggle(); };
  tabbar.replaceChildren(...TabBar(visible.filter((s) => s.tab).map(item), moreButton));
  more.replaceChildren(...SheetLinks(rest.map(item)), el("hr", { className: "menu-sep" }),
    Caption(session.me?.name ?? "Аккаунт"), ...MenuItems(accountItems(route), () => more.close()));
  more.close();
}

// Прежний интерфейс (#248) на время перехода: сервер запоминает выбор и возвращает в тот же раздел (WebInterface.cs)
const OLD_UI = "/ui/old";

// Меню аккаунта (#128): под именем в шапке, на телефоне — в листе «Ещё». Пункты страницы /account ведут к её блокам
function accountItems(route?: RouteName): MenuEntry[] {
  const account = (section?: string) => path("account", { section });
  const theme = themeLabel();
  return [
    { label: "Аккаунт", icon: "user", href: account(), active: route === "account" },
    { label: "Оформление", icon: "sun", href: account("appearance") },
    { label: "Пароль", icon: "lock", href: account("password") },
    { label: "Токены расширения", icon: "key", href: account("tokens") },
    { label: "Telegram", icon: "send", href: account("telegram") },
    { label: "Уведомления", icon: "bell", href: account("notifications") },
    { label: "Отчёт CSV", icon: "download", href: scoped("/api/report?format=csv"), download: true },
    { label: "Прежний интерфейс", icon: "clock", href: OLD_UI },
    "sep",
    { label: theme.label, icon: theme.icon, keepOpen: true, onClick: (node) => {
      cycleTheme();
      const next = themeLabel();
      node.replaceChildren(Icon(next.icon), el("span", { textContent: next.label }));
    } },
    { label: "Выйти", icon: "logout", danger: true, onClick: logout },
  ];
}

let accountMenu: MenuElement | null = null;
function buildAccountMenu(user: Me) {
  accountMenu?.dispose();
  accountMenu = Menu(el("span", { id: "who", textContent: user.name }), accountItems(), { label: "Меню аккаунта" });
  byId("account").replaceChildren(accountMenu);
}

// Палитра команд (#128): Ctrl+K / Cmd+K и поле поиска в шапке; живёт, пока выполнен вход
let palette: PaletteElement | null = null;
function buildPalette() {
  palette?.dispose();
  palette = CommandPalette({
    placeholder: "Раздел, команда…",
    groups: () => {
      const theme = themeLabel();
      return paletteGroups(session.me?.role === "Admin", {
        theme: { label: theme.label, icon: theme.icon, run: cycleTheme },
        logout,
        collect: () => act(() => post("/api/collect/start"), "Сбор запущен — ход виден в «Системе»"),
        checkLlm: () => { setStatus("Проверяем LLM…"); return act(() => post<{ model: string; latencyMs: number }>("/api/llm/check"), (r) => `LLM: ${r.model} ответила за ${r.latencyMs} мс`); },
      });
    },
    sources: vacancySource((q, signal) => api<Vacancy[]>(scoped(`/api/vacancies?${new URLSearchParams({ q, includeHidden: "true" })}`), { signal })),
  });
  const open = () => palette?.open();
  byId("find").replaceChildren(SearchButton("Найти вакансию, команду…", { keys: /Mac|iPhone|iPad/.test(navigator.platform) ? "⌘ K" : "Ctrl K", onClick: open }));
}

async function logout() {
  await post("/api/auth/logout").catch(() => null);
  setStatus("");
  showLogin();
}

// Счётчики в навигации: на проверке и необработанные ответы (кроме отказов) вместе с анкетами и тестами вне hh.ru
let indicatorRequest = 0;

function setIndicator(parent: Element, selector: string, next: HTMLElement | null) {
  const old = parent.querySelector(selector);
  if (!next) old?.remove();
  else if (old) old.replaceWith(next);
  else parent.append(next);
}

function drawIndicators() {
  for (const container of [nav, tabbar, more]) {
    for (const link of container.querySelectorAll<HTMLAnchorElement>("a[href]")) {
      switch (link.getAttribute("href")) {
        case path("review"): setIndicator(link, ".count", Count(counts.review)); break;
        case path("dialogs"): setIndicator(link, ".count", Count(counts.dialogs)); break;
        case path("llm"): setIndicator(link, ".alert", Alert(alerts.llm)); break;
      }
    }
  }
  const moreButton = tabbar.querySelector('button[aria-label="Ещё разделы"]');
  if (moreButton) setIndicator(moreButton, ".alert", Alert(alerts.llm));
}

function resetIndicators() {
  indicatorRequest++;
  counts.review = counts.dialogs = 0;
  alerts = {};
  drawIndicators();
}

async function loadCounts() {
  if (!session.me) return;
  const request = ++indicatorRequest;
  const [stats, open, links, overview] = await Promise.all([
    api<Stats>(scoped("/api/stats")).catch(() => undefined),
    api<Dialog[]>(scoped("/api/dialogs?take=200&handled=false")).catch(() => undefined),
    api<EmployerLink[]>(scoped("/api/dialogs/external-links")).catch(() => undefined),
    api<LlmOverview>(scoped("/api/llm/overview")).catch(() => undefined),
  ]);
  if (request !== indicatorRequest) return;
  if (stats) counts.review = stats.Review ?? 0;
  if (open && links) counts.dialogs = openDialogs(open, links);
  if (overview) alerts.llm = llmAlert(overview);
  drawIndicators();
}

apiChanges.addEventListener("write", (event) => {
  const endpoint = (event as CustomEvent<string>).detail.split("?")[0];
  if (/^\/api\/(?:vacancies|dialogs|llm|profile\/llm|collect)(?:\/|$)/.test(endpoint)) void loadCounts();
});
document.addEventListener("visibilitychange", () => {
  if (!document.hidden) void loadCounts();
});

// Скелетон (#128): пока раздел грузится, вместо пустого экрана — его каркас. Только при смене раздела:
// перерисовка того же раздела (фильтр, сохранение) не мигает, старое содержимое остаётся до прихода нового
let shownRoute: RouteName | null = null;
let stopLiveRefresh: (() => void) | undefined;
const loading = (): Node[] => [
  el("div", { className: "page-skel" }, Skeleton({ lines: 2, label: "Загрузка раздела" })),
  ...[3, 3, 2].map((lines, i) => Card({}, Skeleton({ lines, block: i === 2, label: "Загрузка" }))),
];

// Живое обновление не прошло: карточки остаются на экране, но об этом надо сказать
function showStale(value: boolean) {
  const node = byId("stale");
  if (value === node.hasChildNodes()) return;
  node.replaceChildren(...(value ? [Callout("Нет связи с сервером: данные на экране могли устареть. Обновим, когда связь вернётся.")] : []));
}

function showOffline(retry: () => Promise<void>) {
  shownRoute = null;
  setStatus("");
  view.replaceChildren(Card({
    head: el("h1", { textContent: "Нет связи" }),
  }, el("p", { className: "sub", textContent: "Сервер недоступен. Проверьте подключение и попробуйте снова." }),
  Button("Повторить", { kind: "primary", onClick: retry })));
}

// Раздел обычно приходит быстрее: старый остаётся на экране, каркас — только если ждать дольше
const SKELETON_DELAY_MS = 300;

// top — показать новое содержимое с начала страницы; иначе тот же раздел перерисовывается на месте
async function render({ top = false }: { top?: boolean } = {}) {
  if (!session.me) return;
  stopLiveRefresh?.();
  stopLiveRefresh = undefined;
  const current = ++page.renders;
  // Старые адреса переименованных разделов (#128): /resumes → /candidate, /admin → /system
  const renamed = renamedPath(location.pathname, location.search);
  if (renamed) history.replaceState(null, "", renamed);
  const route = parseRoute(location.pathname, location.search);
  buildNav(route.name);
  const again = route.name === shownRoute;
  const showSkeleton = () => {
    if (current !== page.renders) return;
    shownRoute = null;
    view.style.minHeight = "";
    view.replaceChildren(...loading());
    if (top) window.scrollTo(0, 0);
  };
  let skeleton: ReturnType<typeof setTimeout> | undefined;
  if (shownRoute === null) showSkeleton();
  else if (!again) skeleton = setTimeout(showSkeleton, SKELETON_DELAY_MS);
  if (again) view.setAttribute("aria-busy", "true");
  try {
    let refresh: RefreshView | undefined;
    const content = await routes[route.name](route, (update) => { refresh = update; });
    if (current !== page.renders) return;
    clearTimeout(skeleton);
    if (again && !top) steady(view, () => view.replaceChildren(...nodes(content)));
    else {
      view.style.minHeight = "";
      view.replaceChildren(...nodes(content));
      if (top) window.scrollTo(0, 0);
    }
    revealTab(view.querySelector<HTMLElement>(".views"));
    push.rendered();
    shownRoute = route.name;
    if (refresh) stopLiveRefresh = startLiveRefresh(refresh, () => { void loadCounts(); }, showLogin, showStale);
    // ?section= — блок раздела (пункты меню аккаунта)
    const section = route.query.get("section");
    if (section) document.getElementById(section)?.scrollIntoView({ block: "start" });
  } catch (e) {
    if (current !== page.renders) return;
    clearTimeout(skeleton);
    if (e instanceof ServerUnreachable) {
      showOffline(render);
      return;
    }
    view.replaceChildren(...e instanceof Unauthorized ? [] : [el("p", {}, "Раздел не открылся. ", el("a", { href: OLD_UI, textContent: "Открыть его в прежнем интерфейсе" }))]);
    shownRoute = null;
    if (e instanceof Unauthorized) showLogin();
    setStatus((e as Error).message, true);
  } finally {
    if (current === page.renders) view.removeAttribute("aria-busy");
  }
}

// Переход внутри веба: адрес меняется без перезагрузки; replace — без новой записи в истории, render: false — только адрес
function navigate(url: string, { replace = false, render: draw = true, top: toTop = false }: { replace?: boolean; render?: boolean; top?: boolean } = {}) {
  if (url !== location.pathname + location.search) {
    if (replace) history.replaceState(null, "", url);
    else history.pushState(null, "", url);
  }
  if (!draw) return;
  setStatus(session.viewedUser ? status.textContent ?? "" : "");
  void loadCounts();
  // Фильтр или вкладка того же раздела не уводят страницу наверх; остальное открывается с начала, когда содержимое готово
  void render({ top: toTop || parseRoute(location.pathname, location.search).name !== shownRoute || !usedControl() });
}

async function loadUsers() {
  if (session.me?.role !== "Admin") return;
  const me = session.me;
  const users = await api<User[]>("/api/users").catch(() => [] as User[]);
  viewAs.replaceChildren(el("option", { value: "", textContent: "мои" }),
    ...users.filter((u) => u.id !== me.id).map((u) => el("option", { value: u.id, textContent: u.email })));
  viewAs.value = session.viewedUser ?? "";
  byId("viewing").hidden = users.length < 2;
}

function showLogin() {
  page.renders++;
  stopLiveRefresh?.();
  stopLiveRefresh = undefined;
  session.me = null;
  session.viewedUser = null;
  resetIndicators();
  shownRoute = null;
  view.replaceChildren();
  nav.hidden = tabbar.hidden = more.hidden = true;
  accountMenu?.dispose();
  accountMenu = null;
  palette?.dispose();
  palette = null;
  byId("find").replaceChildren();
  document.body.classList.remove("signed-in");
  byId("viewing").hidden = true;
  loginForm.hidden = false;
  byId("email").focus();
}

async function showSession(user: Me) {
  session.me = user;
  resetIndicators();
  loginForm.hidden = true;
  nav.hidden = tabbar.hidden = false;
  document.body.classList.add("signed-in");
  buildAccountMenu(user);
  buildPalette();
  await Promise.all([loadUsers(), loadCounts()]);
  await render();
}

const push = openFromPush(view, navigate, () => session.me !== null);
Object.assign(app, { render, showLogin, navigate, loadUsers });
initThemeButton(byId<HTMLButtonElement>("theme"));
watchNav(nav.closest<HTMLElement>(".top")!, nav);

loginForm.onsubmit = async (e) => {
  e.preventDefault();
  const password = byId<HTMLInputElement>("password");
  try {
    await post("/api/auth/login", { email: byId<HTMLInputElement>("email").value.trim(), password: password.value });
    password.value = "";
    setStatus("");
    // Вход отвечает учётной записью без признака входа по токену — берём то же, что при открытии страницы
    await showSession(await api<Me>("/api/auth/me"));
  } catch (err) {
    setStatus((err as Error).message, true);
  }
};

viewAs.onchange = () => {
  session.viewedUser = viewAs.value || null;
  shownRoute = null;
  setStatus(session.viewedUser ? `Данные ${viewAs.selectedOptions[0].textContent} — только просмотр` : "");
  resetIndicators();
  void loadCounts();
  void render();
};

// Ссылки на разделы — без перезагрузки страницы; новая вкладка, файлы и /api — как обычно
document.addEventListener("click", (e) => {
  const a = (e.target as Element | null)?.closest?.("a");
  if (!a || e.defaultPrevented) return;
  if (!isAppLink({ href: a.href, target: a.target, download: a.hasAttribute("download"), button: e.button,
    modified: e.ctrlKey || e.metaKey || e.shiftKey || e.altKey }, location.origin)) return;
  e.preventDefault();
  const url = new URL(a.href);
  navigate(url.pathname + url.search);
});

window.addEventListener("popstate", () => { setStatus(session.viewedUser ? status.textContent ?? "" : ""); void loadCounts(); void render(); });

// Старые ссылки и закладки на якорях (/#review, /#vacancies/Queued) — на пути
const legacy = legacyHashPath(location.hash);
if (legacy) history.replaceState(null, "", legacy);
window.addEventListener("hashchange", () => {
  const target = legacyHashPath(location.hash);
  if (target) navigate(target, { replace: true });
});

// Тестовый стенд (#124): /api/version без входа отдаёт метку stage — плашка над шапкой на всех страницах, включая вход
api<{ stage?: string | null }>("/api/version").then((v) => {
  if (!v?.stage) return;
  document.title = `[STAGE] ${document.title}`;
  document.body.prepend(el("div", { className: "stage", role: "status" }, el("b", { textContent: "STAGE" }), ` · ${v.stage} · тестовая база, не боевой сервер`));
}).catch(() => null);

// Сессия могла остаться с прошлого раза
async function restoreSession() {
  // Страница ожила: запасная ссылка из index.html не нужна
  document.getElementById("boot-help")?.remove();
  try {
    await showSession(await api<Me>("/api/auth/me"));
  } catch (error) {
    if (error instanceof ServerUnreachable) showOffline(restoreSession);
    else showLogin();
  }
}

// Если повторная проверка сессии не прошла, экран входа заменяет заглушку в showLogin.
void restoreSession();

if (window.isSecureContext && "serviceWorker" in navigator) {
  navigator.serviceWorker.addEventListener("message", push.onMessage);
  void navigator.serviceWorker.register("/service-worker.js", { updateViaCache: "none" })
    .catch((error: unknown) => console.warn("Не удалось зарегистрировать service worker", error));
}
