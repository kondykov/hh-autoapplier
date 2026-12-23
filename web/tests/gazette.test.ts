// Новый интерфейс (#248): тексты Сводки, поиск фразой, доска вакансий, список и переписка в «Ответах»
import { el, nodes } from "@hh-autoapplier/ui";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Dialog, Search, Vacancy } from "../src/api/types";
import { headline, kicker, lead } from "../src/pages/dashboard-data";
import { dialogs } from "../src/pages/dialogs";
import { review } from "../src/pages/review";
import { sentence } from "../src/pages/searches";
import { vacancies } from "../src/pages/vacancies";
import { parseRoute } from "../src/router";
import { app } from "../src/state";

afterEach(() => {
  document.body.replaceChildren();
  localStorage.clear();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

// Ответы по адресу запроса: порядок запросов страницы тестам не важен
function serve(answers: (url: URL) => unknown) {
  const fetchMock = vi.fn(async (url: string) => new Response(JSON.stringify(answers(new URL(url, "http://localhost")) ?? [])));
  vi.stubGlobal("fetch", fetchMock);
  return fetchMock;
}

describe("Сводка", () => {
  it.each([[0, 0, "Всё разобрано."], [1, 0, "Вас ждёт 1 дело."], [11, 0, "Вас ждут 11 дел."], [22, 3, "Вас ждут 22 дела. И есть хорошие новости."]])("дел %i, новостей %i", (todo, good, text) => {
    expect(headline(todo, good)).toBe(text);
  });

  it("вводка: новости, а без них — сколько отправлено", () => {
    const totals = (over: object) => ({ period: 30, totals: { invited: 0, interviews: 0, sent: 0, ...over } }) as Parameters<typeof lead>[0];
    expect(lead(totals({ invited: 6, interviews: 2 }))).toContain("За 30 дней: 6 приглашений и 2 собеседования.");
    expect(lead(totals({ sent: 21 }))).toBe("За 30 дней отправлено 21 отклик, приглашений пока нет.");
    expect(lead(totals({}))).toBe("За 30 дней откликов не было.");
  });

  it("надзаголовок — по времени суток", () => {
    expect(kicker(new Date(2026, 11, 23, 9))).toBe("Сводка на утро · среда, 23 декабря");
    expect(kicker(new Date(2026, 11, 23, 21))).toContain("на вечер");
  });
});

describe("поиск фразой", () => {
  const text = (s: Partial<Search>) => el("p", {}, sentence({ query: "C#", ...s } as Search)).textContent!.replace(/\s/g, " ").trim();
  it("все правила", () => {
    expect(text({ area: "1", sources: ["hh", "habr"], rules: { minSalaryRub: 200000, allowedFormats: ["Удалённо", "Гибрид"], excludeKeywords: ["1С", "Bitrix"] } } as Partial<Search>))
      .toBe("Ищу C#, Москва, от 200 000 ₽, удалённо или гибрид, на hh.ru и Хабр Карьера. Не нужны: 1С, Bitrix.");
  });
  it("без правил и с неизвестным регионом", () => {
    expect(text({})).toBe("Ищу C#, регион любой, на hh.ru.");
    expect(text({ area: "777" })).toContain("регион 777");
  });
});

describe("доска вакансий", () => {
  const vacancy = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Queued" } as Vacancy;
  it("колонка на состояние, карточка открывается рядом и адрес её помнит", async () => {
    const navigate = vi.spyOn(app, "navigate");
    serve((url) => url.pathname === "/api/vacancies" ? (url.searchParams.get("status") === "Queued" ? [vacancy] : [])
      : url.pathname === "/api/stats" ? (url.searchParams.has("manual") ? {} : { Queued: 7 }) : []);
    document.body.append(...nodes(await vacancies(parseRoute("/vacancies", "?layout=board"), () => {})));
    expect([...document.querySelectorAll(".board-col header span")].map((n) => n.textContent)).toEqual(["В очереди", "Отправлено", "Приглашения", "Собеседования", "Отказы", "Ошибки"]);
    expect(document.querySelector(".board-all")?.textContent).toContain("1 из 7");
    expect(document.querySelector("article")).toBeNull();
    document.querySelector<HTMLAnchorElement>(".board-card")!.click();
    expect(document.querySelector(".board-detail article")?.textContent).toContain("Acme");
    expect(navigate).toHaveBeenCalledWith(expect.stringContaining("id=42"), { replace: true, render: false });
  });
});

describe("Ответы", () => {
  const message = (chatId: number, over: Partial<Dialog> = {}) => ({ chatId, company: `Компания ${chatId}`, text: `Вопрос ${chatId}`, at: "2026-12-22T10:00:00Z", kind: "Question", ...over }) as Dialog;
  it("видна одна переписка, черновик другой не теряется, отказов в списке нет", async () => {
    serve((url) => url.pathname === "/api/dialogs" ? [message(1), message(2), message(3, { kind: "Rejection" })] : []);
    document.body.append(...nodes(await dialogs(parseRoute("/dialogs"))));
    const shown = () => [...document.querySelectorAll<HTMLElement>("article")].filter((a) => !a.hidden).map((a) => a.dataset.chat);
    const rows = [...document.querySelectorAll<HTMLAnchorElement>(".split-row")];
    expect(rows).toHaveLength(2);
    expect(shown()).toEqual(["1"]);
    document.querySelector<HTMLTextAreaElement>("article textarea")!.value = "Мой ответ";
    rows[1].click();
    expect(shown()).toEqual(["2"]);
    rows[0].click();
    expect(shown()).toEqual(["1"]);
    expect(document.querySelector<HTMLTextAreaElement>("article textarea")!.value).toBe("Мой ответ");
  });
});

describe("правки по снимкам", () => {
  const item = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Review" } as Vacancy;
  it("в очереди писем видна причина проверки, а не прошлые отказы", async () => {
    serve(() => [{ ...item, statusReason: "LLM сомневается: офис в другом городе", employerRejections: { count: 2, items: [] } }]);
    document.body.append(...nodes(await review(parseRoute("/review"), () => {})));
    expect(document.querySelector(".split-row .why")?.textContent).toBe("офис в другом городе");
  });

  it("список состояний не повторяет вкладки, но выбранное ссылкой показывает", async () => {
    serve(() => []);
    const states = async (query: string) => {
      document.body.replaceChildren(...nodes(await vacancies(parseRoute("/vacancies", query), () => {})));
      return [...document.querySelectorAll<HTMLOptionElement>(".filter-select option")].map((o) => o.value);
    };
    expect(await states("?view=all")).not.toContain("Applied");
    expect(await states("?view=all&status=Applied")).toContain("Applied");
    expect(document.querySelector<HTMLSelectElement>(".filter-select select")!.value).toBe("Applied");
  });
});
