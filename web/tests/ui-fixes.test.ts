// Замечания по UI (#185): черновик при конфликте, раскрытие блоков, фокус, признак устаревших данных, счётчик ответов, клик по уведомлению
import { nodes } from "@hh-autoapplier/ui";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Dialog, EmployerLink, Vacancy } from "../src/api/types";
import { salary } from "../src/format";
import { startLiveRefresh, type RefreshView, type WatchView } from "../src/live-refresh";
import { openFromPush } from "../src/open-from-push";
import { dialogs, openDialogs } from "../src/pages/dialogs";
import { review } from "../src/pages/review";
import { vacancies } from "../src/pages/vacancies";
import { browserNotifications } from "../src/pages/web-push";
import { parseRoute, type Route } from "../src/router";
import { setTheme } from "../src/theme";
import indexHtml from "../index.html?raw";
import pushEvents from "../static/push-events.js?raw";

const vacancy: Vacancy = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Review" };
const link: EmployerLink = { chatId: 1, title: "Backend", company: "Acme", key: "k", url: "https://forms.example/1", domain: "forms.example",
  kind: "Form", state: "Pending", quote: "Заполните анкету", detectedAt: "2026-12-22T00:00:00Z" };
const json = (value: unknown) => new Response(JSON.stringify(value));
const button = (text: string) => [...document.querySelectorAll("button")].find((b) => b.textContent === text);

afterEach(() => {
  document.head.replaceChildren();
  document.body.replaceChildren();
  delete document.documentElement.dataset.theme;
  localStorage.clear();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

async function mount(page: (route: Route, watch: WatchView) => Promise<unknown>, route: Route, ...answers: unknown[]) {
  const fetchMock = vi.fn();
  for (const answer of answers) fetchMock.mockResolvedValueOnce(json(answer));
  vi.stubGlobal("fetch", fetchMock);
  let refresh!: RefreshView;
  document.body.append(...nodes(await page(route, (update) => { refresh = update; }) as Node[]));
  return () => refresh(new AbortController().signal);
}

describe("живое обновление карточек", () => {
  const question = { type: "Text", question: "Опыт?", options: [], answer: ["Три года"] };
  const conflict = [[{ ...vacancy, questions: [question] }], [{ ...vacancy, questions: [{ ...question, question: "Опыт с C#?" }] }]];

  it("при конфликте анкеты черновик копируется кнопкой", async () => {
    const refresh = await mount(review, parseRoute("/review"), ...conflict);
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue();
    document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value = "Пять лет";
    await refresh();
    button("Скопировать черновик")!.click();
    await vi.waitFor(() => expect(button("Скопировано")).toBeDefined());
    expect(writeText).toHaveBeenCalledWith("Опыт?:\nПять лет");
    button("Обновить карточку")!.click();
    expect(document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value).toBe("Три года");
  });

  it("без буфера обмена черновик показан для Ctrl+C", async () => {
    const refresh = await mount(review, parseRoute("/review"), ...conflict);
    vi.spyOn(navigator.clipboard, "writeText").mockRejectedValue(new Error("нет доступа"));
    document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value = "Пять лет";
    await refresh();
    button("Скопировать черновик")!.click();
    await vi.waitFor(() => expect(document.querySelector<HTMLTextAreaElement>("[data-live-draft] textarea")?.value).toBe("Опыт?:\nПять лет"));
  });

  it("свёрнутый блок остаётся свёрнутым, когда меняется число в подписи", async () => {
    const request = { type: "Other", text: "Портфолио", closed: false };
    const refresh = await mount(review, parseRoute("/review"),
      [{ ...vacancy, letterRequests: [request] }], [{ ...vacancy, letterRequests: [request, request] }]);
    const block = () => [...document.querySelectorAll("details")].find((d) => d.textContent!.startsWith("Просьбы к письму"))!;
    expect(block().open).toBe(true);
    block().open = false;
    await refresh();
    expect(block().querySelector("summary")!.textContent).toBe("Просьбы к письму (2)");
    expect(block().open).toBe(false);
  });

  it("фокус остаётся на той же кнопке, а если её больше нет — на карточке", async () => {
    const queued = { ...vacancy, status: "Queued" };
    const refresh = await mount(vacancies, parseRoute("/vacancies"), [], [queued], { providers: [] }, {}, {},
      [{ ...queued, score: 60 }], [{ ...queued, status: "Applied" }]);
    button("Пропустить")!.focus();
    await refresh();
    expect(document.activeElement).toBe(button("Пропустить"));
    await refresh();
    expect(document.activeElement).toBe(document.querySelector("article"));
  });

  it("сообщает, что данные устарели, и снимает признак после успешного обновления", async () => {
    vi.useFakeTimers();
    vi.spyOn(document, "hidden", "get").mockReturnValue(false);
    vi.spyOn(navigator, "onLine", "get").mockReturnValue(true);
    const stale = vi.fn();
    const stop = startLiveRefresh(vi.fn().mockRejectedValueOnce(new TypeError("network")).mockResolvedValue(false), vi.fn(), vi.fn(), stale);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(stale.mock.calls).toEqual([[true]]);
    await vi.advanceTimersByTimeAsync(15_000);
    expect(stale).toHaveBeenLastCalledWith(false);
    window.dispatchEvent(new Event("offline"));
    expect(stale).toHaveBeenLastCalledWith(true);
    stop();
    expect(stale).toHaveBeenLastCalledWith(false);
  });
});

describe("ответы работодателей", () => {
  it("счётчик — сообщения без отказов и ссылки, которые ждут действий", () => {
    const messages = [{ chatId: 1, kind: "Question" }, { chatId: 2, kind: "Rejection" }] as Dialog[];
    expect(openDialogs(messages, [link, { ...link, state: "Completed" }])).toBe(2);
  });

  it("внешняя анкета открывается ссылкой, а не кнопкой", async () => {
    await mount(dialogs, parseRoute("/dialogs", "?tab=external"), [link, { ...link, key: "2", state: "Completed" }]);
    const open = document.querySelector<HTMLAnchorElement>("article a.button")!;
    expect([open.textContent, open.href, open.target, open.rel]).toEqual(["Открыть forms.example", link.url, "_blank", "noopener noreferrer"]);
    expect(document.querySelector("details > summary")!.textContent).toBe("Обработанные ссылки (1)");
  });
});

it("полоса окна приложения следует за выбранной темой", () => {
  document.head.innerHTML = indexHtml.match(/<meta name="theme-color".*>/g)!.join("");
  const colors = () => [...document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]')].map((m) => m.content);
  const system = colors();
  setTheme("light");
  expect(new Set(colors())).toEqual(new Set([system[0]]));
  setTheme("system");
  expect(colors()).toEqual(system);
});

it("без HTTPS причина названа, браузер ни при чём", async () => {
  vi.stubGlobal("isSecureContext", false);
  expect((await browserNotifications()).textContent).toContain("только по HTTPS");
});

describe("клик по уведомлению", () => {
  const target = "https://app.example/review";

  async function click(windows: ReturnType<typeof appWindow>[]) {
    const handlers: Record<string, (event: unknown) => void> = {};
    const openWindow = vi.fn();
    const scope = { location: { origin: "https://app.example" }, clients: { matchAll: async () => windows, openWindow },
      addEventListener: (name: string, handler: (event: unknown) => void) => { handlers[name] = handler; } };
    new Function("self", pushEvents)(scope);
    let done: Promise<void> | undefined;
    handlers.notificationclick({ notification: { close: vi.fn(), data: { path: "/review" } }, waitUntil: (p: Promise<void>) => { done = p; } });
    await done;
    return openWindow;
  }

  // Окно приложения с полем ввода; reachable: false — страница не отвечает worker'у
  function appWindow(url: string, reachable = true) {
    const view = document.createElement("section");
    view.append(document.createElement("textarea"));
    const navigate = vi.fn();
    const push = openFromPush(view, navigate, () => true);
    return { url, navigate, push, focus: vi.fn(),
      type: () => view.querySelector("textarea")!.dispatchEvent(new Event("input", { bubbles: true })),
      postMessage: (data: unknown, ports: MessagePort[]) => { if (reachable) push.onMessage({ data, ports } as unknown as MessageEvent); } };
  }

  it("открытый раздел получает фокус без перехода", async () => {
    const other = appWindow("https://app.example/dashboard");
    const exact = appWindow(target);
    expect(await click([other, exact])).not.toHaveBeenCalled();
    expect(exact.focus).toHaveBeenCalled();
    expect(exact.navigate).not.toHaveBeenCalled();
    expect(other.focus).not.toHaveBeenCalled();
  });

  it("другой раздел — переход внутри того же окна", async () => {
    const other = appWindow("https://app.example/dashboard");
    expect(await click([other])).not.toHaveBeenCalled();
    expect(other.navigate).toHaveBeenCalledWith("/review");
    expect(other.focus).toHaveBeenCalled();
  });

  it("несохранённый ввод не теряется: новое окно, а после отрисовки раздела — снова то же", async () => {
    const other = appWindow("https://app.example/dialogs");
    other.type();
    expect(await click([other])).toHaveBeenCalledWith(target);
    expect(other.navigate).not.toHaveBeenCalled();
    other.push.rendered();
    expect(await click([other])).not.toHaveBeenCalled();
  });

  it("окон нет или окно не отвечает — новое окно", async () => {
    expect(await click([])).toHaveBeenCalledWith(target);
    expect(await click([appWindow("https://app.example/dashboard", false)])).toHaveBeenCalledWith(target);
  });
});

describe("Валюта зарплаты", () => {
  it("код hh.ru — знаком, незнакомый код — как есть", () => {
    expect(salary({ salaryFrom: 200000, salaryTo: null, salaryCurrency: "RUR" })).toContain("₽");
    expect(salary({ salaryFrom: 200000, salaryTo: null, salaryCurrency: "RUR" })).not.toContain("RUR");
    expect(salary({ salaryFrom: 200000, salaryTo: null, salaryCurrency: "KZT" })).toContain("KZT");
  });
});
