// Страницы, где человек решает об откликах (#180): «Проверка», «Вакансии», «Ответы работодателей».
// Проверяется то, что уходит на сервер, и что видно после решения; живое обновление — в live-vacancy-updates.test.ts
import { nodes, type Child } from "@hh-autoapplier/ui";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Dialog, EmployerLink, Vacancy } from "../src/api/types";
import { dialogs } from "../src/pages/dialogs";
import { review } from "../src/pages/review";
import { vacancies } from "../src/pages/vacancies";
import { parseRoute } from "../src/router";
import { app, session } from "../src/state";

interface Sent { method: string; path: string; body: unknown }

const vacancy: Vacancy = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Review" };
const originalApp = { ...app };
let sent: Sent[];
let routes: Record<string, unknown>;

// Сервер для теста: ответ — по «МЕТОД /путь» без параметров; число — код ошибки. Неизвестный запрос роняет тест
beforeEach(() => {
  sent = [];
  routes = {};
  vi.stubGlobal("fetch", vi.fn(async (url: string, options: RequestInit = {}) => {
    const method = options.method ?? "GET";
    sent.push({ method, path: url, body: options.body ? JSON.parse(String(options.body)) : undefined });
    const key = `${method} ${url.split("?")[0]}`;
    if (!(key in routes)) throw new Error(`неожиданный запрос ${key}`);
    const answer = routes[key];
    return typeof answer === "number"
      ? new Response(JSON.stringify({ message: `ошибка ${answer}` }), { status: answer })
      : new Response(JSON.stringify(answer));
  }));
});

afterEach(() => {
  session.viewedUser = null;
  Object.assign(app, originalApp);
  document.body.replaceChildren();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function mount(content: Child) {
  const status = document.createElement("div");
  status.id = "status";
  const view = document.createElement("main");
  view.id = "view";
  view.append(...nodes(content));
  document.body.append(status, view);
}

const button = (text: string, root: ParentNode = document) =>
  [...root.querySelectorAll<HTMLButtonElement>("button")].find((b) => b.textContent === text);
const press = (text: string, root?: ParentNode) => {
  const found = button(text, root);
  if (!found) throw new Error(`нет кнопки «${text}»`);
  found.click();
};
const status = () => document.querySelector("#status")!;
const card = () => document.querySelector<HTMLElement>("article.card")!;
const posts = () => sent.filter((r) => r.method === "POST");

describe("Проверка", () => {
  const REVIEW = "POST /api/vacancies/42/review";
  const open = async (...items: Vacancy[]) => {
    routes["GET /api/vacancies"] = items;
    routes[REVIEW] = {};
    mount(await review(parseRoute("/review"), () => {}));
  };
  const decided = () => vi.waitFor(() => expect(card().classList.contains("decided")).toBe(true));

  it("показывает вакансии по убыванию балла", async () => {
    await open({ ...vacancy, id: "1", title: "Слабая", score: 10 }, { ...vacancy, id: "2", title: "Сильная", score: 90 });
    expect([...document.querySelectorAll("article h2")].map((h) => h.textContent)).toEqual(["Сильная", "Слабая"]);
    expect(sent[0].path).toContain("status=Review");
  });

  it("«Одобрить» без правок не отправляет письмо и ответы: остаются варианты LLM", async () => {
    await open({ ...vacancy, coverLetter: "Письмо LLM", questions: [{ type: "Text", question: "Опыт?", options: [], answer: ["Три года"] }] });
    press("Одобрить");
    await decided();
    expect(posts()).toEqual([{ method: "POST", path: "/api/vacancies/42/review", body: { approve: true, coverLetter: null, answers: null } }]);
    expect(card().textContent).toContain("одобрено, в очереди");
    expect(button("Одобрить")!.disabled).toBe(true);
    expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.disabled).toBe(true);
    expect(status().textContent).toContain("Без решения: 0");
  });

  it("«Одобрить» с правками отправляет своё письмо и ответы на все вопросы по порядку", async () => {
    await open({ ...vacancy, coverLetter: "Письмо LLM", questions: [
      { type: "Text", question: "Опыт?", options: [], answer: ["Три года"] },
      { type: "Radio", question: "Город?", options: ["Москва", "Тверь"], answer: ["Москва"] },
      { type: "Checkbox", question: "Языки?", options: ["C#", "Go"], answer: ["C#"] },
    ] });
    document.querySelector<HTMLTextAreaElement>("#letter-42")!.value = "  Моё письмо ";
    document.querySelector<HTMLSelectElement>("#answer-42-1")!.value = "Тверь";
    document.querySelector<HTMLInputElement>("#answer-42-2-1")!.checked = true;
    press("Одобрить");
    await decided();
    expect(posts()[0].body).toEqual({ approve: true, coverLetter: "Моё письмо", answers: [["Три года"], ["Тверь"], ["C#", "Go"]] });
  });

  it("сохранённый ответ помечен (#205)", async () => {
    const text = { type: "Text", options: [], answer: ["Да"] };
    await open({ ...vacancy, questions: [{ ...text, question: "Город?", remembered: true }, { ...text, question: "Опыт?" }] });
    expect([...document.querySelectorAll(".reason")].map((r) => r.textContent.includes("Из сохранённых"))).toEqual([true, false]);
  });

  describe("свой текст к варианту (#202)", () => {
    const options = ["Друзья", "Свой вариант"];
    const own = () => document.querySelector<HTMLTextAreaElement>("#answer-42-0-own")!;

    it("Radio: текст LLM виден; без правок ответы не отправляются", async () => {
      await open({ ...vacancy, questions: [{ type: "Radio", question: "Откуда?", options, answer: ["Свой вариант: DotNext"], ownOption: "Свой вариант" }] });
      expect([own().hidden, own().value]).toEqual([false, "DotNext"]);
      press("Одобрить");
      await decided();
      expect(posts()[0].body).toMatchObject({ answers: null });
    });

    it("Radio: поле появляется при выборе, ответ уходит вместе с вариантом", async () => {
      await open({ ...vacancy, questions: [{ type: "Radio", question: "Откуда?", options, answer: ["Друзья"], ownOption: "Свой вариант" }] });
      expect(own().hidden).toBe(true);
      const select = document.querySelector<HTMLSelectElement>("#answer-42-0")!;
      select.value = "Свой вариант";
      select.dispatchEvent(new Event("change"));
      expect(own().hidden).toBe(false);
      own().value = "  с конференции ";
      press("Одобрить");
      await decided();
      expect(posts()[0].body).toMatchObject({ answers: [["Свой вариант: с конференции"]] });
    });

    it("Checkbox: свой текст рядом с готовыми вариантами", async () => {
      await open({ ...vacancy, questions: [{ type: "Checkbox", question: "Откуда?", options, answer: ["Друзья"], ownOption: "Свой вариант" }] });
      const box = document.querySelector<HTMLInputElement>("#answer-42-0-1")!;
      box.checked = true;
      box.dispatchEvent(new Event("change"));
      own().value = "с конференции";
      press("Одобрить");
      await decided();
      expect(posts()[0].body).toMatchObject({ answers: [["Друзья", "Свой вариант: с конференции"]] });
    });
  });

  it("«Отклонить» отправляет причину, пустая причина — null", async () => {
    await open(vacancy);
    document.querySelector<HTMLInputElement>('[aria-label="Причина отказа"]')!.value = " далеко ";
    press("Отклонить");
    await decided();
    expect(posts()[0].body).toEqual({ approve: false, reason: "далеко" });

    document.body.replaceChildren();
    sent = [];
    await open(vacancy);
    press("Отклонить");
    await decided();
    expect(posts()[0].body).toEqual({ approve: false, reason: null });
  });

  it("ошибка сервера: карточка не решена, правки и кнопки остаются", async () => {
    await open(vacancy);
    routes[REVIEW] = 409;
    const letter = document.querySelector<HTMLTextAreaElement>("#letter-42")!;
    letter.value = "Моё письмо";
    press("Одобрить");
    await vi.waitFor(() => expect(status().className).toBe("error"));
    expect(status().textContent).toBe("«Backend»: ошибка 409");
    expect(card().classList.contains("decided")).toBe(false);
    expect([letter.value, letter.disabled, button("Одобрить")!.disabled, button("Отклонить")!.disabled]).toEqual(["Моё письмо", false, false, false]);
  });

  it("сессия кончилась — показывается вход", async () => {
    await open(vacancy);
    routes[REVIEW] = 401;
    app.showLogin = vi.fn();
    press("Одобрить");
    await vi.waitFor(() => expect(app.showLogin).toHaveBeenCalledOnce());
  });

  it("клавиша A одобряет только текущую карточку и переходит к следующей", async () => {
    await open({ ...vacancy, id: "1", title: "Первая", score: 90 }, { ...vacancy, id: "2", title: "Вторая", score: 10 });
    routes["POST /api/vacancies/1/review"] = {};
    const key = (code: string) => document.dispatchEvent(new KeyboardEvent("keydown", { code }));
    // Без выбранной карточки клавиша только выбирает первую
    key("KeyA");
    expect(posts()).toHaveLength(0);
    key("KeyA");
    await decided();
    expect(posts().map((r) => r.path)).toEqual(["/api/vacancies/1/review"]);
    expect(document.querySelector("article:not([hidden]) h2")!.textContent).toBe("Вторая");
  });

  it("слева список, справа карточка выбранной: решённая остаётся открытой и гаснет в списке, дальше — кнопкой", async () => {
    await open({ ...vacancy, id: "1", title: "Первая", score: 90 }, { ...vacancy, id: "2", title: "Вторая", score: 10 });
    routes["POST /api/vacancies/1/review"] = {};
    const rows = () => [...document.querySelectorAll<HTMLAnchorElement>(".split-row")];
    const shown = () => [...document.querySelectorAll("article:not([hidden]) h2")].map((h) => h.textContent);
    expect([rows().length, shown(), document.querySelector(".split")!.classList.contains("open")]).toEqual([2, ["Первая"], false]);
    press("Одобрить");
    await decided();
    await vi.waitFor(() => expect(rows()[0].classList.contains("decided")).toBe(true));
    expect(shown()).toEqual(["Первая"]);
    press("Следующая →");
    expect(shown()).toEqual(["Вторая"]);
    expect(rows()[1].getAttribute("aria-current")).toBe("true");
    // К решённой можно вернуться из списка
    rows()[0].click();
    expect(shown()).toEqual(["Первая"]);
  });

  it("правки письма не теряются при переходе между вакансиями", async () => {
    await open({ ...vacancy, id: "1", score: 90 }, { ...vacancy, id: "2", score: 10 });
    document.querySelector<HTMLTextAreaElement>("#letter-1")!.value = "Моё письмо";
    const rows = () => [...document.querySelectorAll<HTMLAnchorElement>(".split-row")];
    rows()[1].click();
    rows()[0].click();
    expect(document.querySelector<HTMLTextAreaElement>("#letter-1")!.value).toBe("Моё письмо");
  });

  it("просьба без ответа: письмо можно написать заново", async () => {
    const letterRequests = [{ type: "Other", text: "Пришлите ссылку на код", value: null, answer: null, closed: false }] as unknown as Vacancy["letterRequests"];
    await open({ ...vacancy, coverLetter: "Письмо", coverLetterModel: "model", letterRequests, letterRequestsState: "Found" });
    routes["POST /api/llm/letters/42/rewrite"] = { written: 1, failed: 0, stoppedBy: null };
    press("Написать письмо заново");
    await vi.waitFor(() => expect(posts()).toEqual([{ method: "POST", path: "/api/llm/letters/42/rewrite" }]));
  });

  it("просьба без ответа: письмо, поправленное человеком, заново не пишется", async () => {
    const letterRequests = [{ type: "Other", text: "Пришлите ссылку на код", value: null, answer: null, closed: false }] as unknown as Vacancy["letterRequests"];
    await open({ ...vacancy, coverLetter: "Моё", coverLetterModel: "manual", letterRequests, letterRequestsState: "Found" });
    expect(document.querySelector("#view")!.textContent).not.toContain("Написать письмо заново");
  });

  it("кодовое слово вставляется в письмо только по кнопке", async () => {
    const letterRequests = [{ type: "CodeWord", text: "Напишите слово", value: "кактус", closed: false }] as unknown as Vacancy["letterRequests"];
    await open({ ...vacancy, letterRequests, letterRequestsState: "Found" });
    routes["POST /api/vacancies/42/letter-requests/resolve"] = { ...vacancy, coverLetter: "Письмо. кактус" };
    press("Вставить слово «кактус»");
    await vi.waitFor(() => expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.value).toBe("Письмо. кактус"));
    expect(posts()).toEqual([{ method: "POST", path: "/api/vacancies/42/letter-requests/resolve", body: { confirmCodeWords: [0] } }]);
  });

  it("чужие данные — только чтение", async () => {
    session.viewedUser = "u1";
    await open(vacancy);
    expect(button("Одобрить")).toBeUndefined();
    expect(button("Отклонить")).toBeUndefined();
    expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.disabled).toBe(true);
    expect(sent[0].path).toContain("userId=u1");
  });
});

describe("Вакансии", () => {
  const STATUS = "POST /api/vacancies/42/status";
  const open = async (item: Partial<Vacancy>, providers: unknown[] = []) => {
    routes["GET /api/vacancies"] = [{ ...vacancy, ...item }];
    routes["GET /api/searches"] = [];
    routes["GET /api/llm/providers"] = { providers };
    routes[STATUS] = {};
    mount(await vacancies(parseRoute("/vacancies", "?view=all"), () => {}));
  };

  it("«Пропустить» из очереди с причиной, «Отменить» возвращает в очередь", async () => {
    await open({ status: "Queued" });
    document.querySelector<HTMLInputElement>('[aria-label="Причина пропуска"]')!.value = "далеко";
    press("Пропустить");
    await vi.waitFor(() => expect(button("Отменить")).toBeDefined());
    expect(posts()[0].body).toEqual({ status: "Skipped", reason: "пропущено вручную: далеко" });
    expect(card().classList.contains("decided")).toBe(true);

    press("Отменить");
    await vi.waitFor(() => expect(button("Пропустить")).toBeDefined());
    expect(posts()[1].body).toEqual({ status: "Queued" });
    expect(card().classList.contains("decided")).toBe(false);
  });

  it("ожидающая оценки пропускается без «Отменить»: вернуть её на оценку нельзя", async () => {
    await open({ status: "Pending" });
    press("Пропустить");
    await vi.waitFor(() => expect(document.querySelector(".toast")).not.toBeNull());
    expect(posts()[0].body).toEqual({ status: "Skipped", reason: "пропущено вручную" });
    expect(button("Отменить")).toBeUndefined();
  });

  it("отсеянная возвращается в очередь, отмена восстанавливает прежнюю причину", async () => {
    await open({ status: "Skipped", statusReason: "стоп-слово «php»", dismissed: true });
    press("В очередь");
    await vi.waitFor(() => expect(button("Отменить")).toBeDefined());
    press("Отменить");
    await vi.waitFor(() => expect(posts()).toHaveLength(2));
    expect(posts().map((r) => r.body)).toEqual([{ status: "Queued" }, { status: "Skipped", reason: "стоп-слово «php»" }]);
  });

  it("у «ошибки» нет «Скрыть» и «Оценить заново»: отклик мог уйти на hh.ru", async () => {
    await open({ status: "Failed" });
    expect(button("В очередь")).toBeDefined();
    expect(button("Скрыть")).toBeUndefined();
    expect(button("Оценить заново")).toBeUndefined();
  });

  it("«Оценить заново»: вакансия в архиве не оценивалась", async () => {
    await open({ status: "Skipped", dismissed: true });
    routes["POST /api/vacancies/42/reevaluate"] = { ...vacancy, status: "Skipped", statusReason: "вакансия в архиве" };
    press("Оценить заново");
    await vi.waitFor(() => expect(card().textContent).toContain("не оценивалась: вакансия в архиве"));
    expect(button("В очередь")).toBeUndefined();
  });

  it("решения по сомнительной — только в «Проверке», отправленную изменить нельзя", async () => {
    await open({ status: "Review" });
    expect(card().querySelector<HTMLAnchorElement>('a[href="/review"]')).not.toBeNull();
    expect(card().querySelector("button")).toBeNull();
    document.body.replaceChildren();
    await open({ status: "Applied" });
    expect(card().querySelector("button")).toBeNull();
  });

  it("ошибка сервера: карточка и кнопки на месте, тоста нет", async () => {
    await open({ status: "Queued" });
    routes[STATUS] = 409;
    press("Пропустить");
    await vi.waitFor(() => expect(status().className).toBe("error"));
    expect(button("Пропустить")).toBeDefined();
    expect(card().classList.contains("decided")).toBe(false);
    expect(document.querySelector(".toast")).toBeNull();
  });

  it("список подключений LLM недоступен — вакансии всё равно показаны", async () => {
    routes["GET /api/llm/providers"] = 500;
    routes["GET /api/vacancies"] = [vacancy];
    routes["GET /api/searches"] = [];
    mount(await vacancies(parseRoute("/vacancies"), () => {}));
    expect(card().textContent).toContain("Backend");
  });
});

describe("Вакансии не с hh.ru: отклик делает человек (#32)", () => {
  const habr: Vacancy = { ...vacancy, id: "habr-7", source: "habr", url: "https://career.habr.com/vacancies/7", status: "Queued", coverLetter: "Здравствуйте!" };
  const searchList = [{ id: "1", name: "dotnet", query: "C#", enabled: true, sources: ["hh", "habr"] }];
  const open = async (query: string, v: Vacancy = habr) => {
    routes["GET /api/searches"] = searchList;
    routes["GET /api/vacancies"] = [v];
    routes["GET /api/llm/providers"] = { providers: [] };
    routes[`POST /api/vacancies/${v.id}/status`] = { ...v, status: "Applied" };
    mount(await vacancies(parseRoute("/vacancies", query), () => {}));
  };
  const listRequest = () => sent.find((r) => r.path.startsWith("/api/vacancies?"))!.path;

  it("вкладка запрашивает только ручные, «В очереди» — только расширение", async () => {
    await open("?view=manual");
    expect(listRequest()).toContain("manual=true");
    expect(listRequest()).toContain("status=Queued");
    expect(document.body.textContent).toContain("Откликнуться самому");

    sent.length = 0;
    document.body.replaceChildren();
    await open("?view=queued");
    expect(listRequest()).toContain("manual=false");
  });

  it("без поисков на других сайтах вкладки и фильтра по сайту нет", async () => {
    searchList[0].sources = ["hh"];
    await open("?view=all", { ...vacancy, status: "Queued" });
    searchList[0].sources = ["hh", "habr"];
    expect(document.body.textContent).not.toContain("Откликнуться самому");
    expect(button("Я откликнулся")).toBeUndefined();
  });

  it("ссылка ведёт на сайт, письмо копируется", async () => {
    const writeText = vi.fn(async () => {});
    vi.stubGlobal("navigator", { clipboard: { writeText } });
    await open("?view=manual");
    const link = [...document.querySelectorAll("a")].find((a) => a.textContent === "Открыть вакансию")!;
    expect(link.href).toBe(habr.url);
    press("Скопировать письмо");
    await vi.waitFor(() => expect(writeText).toHaveBeenCalledWith("Здравствуйте!"));
    expect(posts()).toHaveLength(0);
  });

  it("без письма ряд кнопок тот же: копирование выключено, причина — в карточке", async () => {
    await open("?view=manual", { ...habr, coverLetter: null });
    expect(button("Скопировать письмо")!.disabled).toBe(true);
    expect(card().textContent).toContain("письма пока нет");
    expect([...card().querySelectorAll(".action-groups > .actions")].map((group) => [...group.querySelectorAll("a, button:not([hidden])")].map((b) => b.textContent)))
      .toEqual([["Открыть вакансию", "Скопировать письмо", "Я откликнулся"], ["Пропустить…"]]);
  });

  it("фильтр по сайту — только когда есть выбор, скрытые — одним переключателем", async () => {
    const siteFilter = () => [...document.querySelectorAll(".filter-select")].some((n) => n.textContent!.startsWith("Сайт"));
    await open("?view=manual");
    expect(siteFilter()).toBe(false);
    expect(button("Показать скрытые")!.getAttribute("aria-pressed")).toBe("false");
    document.body.replaceChildren();
    await open("?view=all&hidden=1");
    expect(siteFilter()).toBe(true);
    expect(button("Показать скрытые")!.getAttribute("aria-pressed")).toBe("true");
  });

  it("«Я откликнулся» отмечает отправленной только после подтверждения", async () => {
    await open("?view=manual");
    press("Я откликнулся");
    const dialog = await vi.waitFor(() => document.querySelector("dialog, [role=dialog], [role=alertdialog]") ?? Promise.reject(new Error("нет окна")));
    expect(posts()).toHaveLength(0);
    press("Я откликнулся", dialog);
    await vi.waitFor(() => expect(posts()).toHaveLength(1));
    expect(posts()[0]).toMatchObject({ path: "/api/vacancies/habr-7/status", body: { status: "Applied" } });
    await vi.waitFor(() => expect(card().classList.contains("decided")).toBe(true));
    expect(button("Пропустить")).toBeUndefined();
    expect(card().querySelector(".action-groups")!.textContent).toBe("отклик отмечен");
  });
});

describe("Вакансии: список и подробности (#222)", () => {
  const a: Vacancy = { ...vacancy, id: "1", title: "Первая", status: "Queued", salaryFrom: 200000, salaryCurrency: "RUR" };
  const b: Vacancy = { ...vacancy, id: "2", title: "Вторая", status: "Queued", workFormat: "Удалённо", coverLetter: "Здравствуйте!" };
  let refresh!: (signal: AbortSignal) => Promise<boolean>;
  const open = async (query = "", ...items: Vacancy[]) => {
    routes["GET /api/searches"] = [];
    routes["GET /api/llm/providers"] = { providers: [] };
    routes["GET /api/vacancies"] = items.length ? items : [a, b];
    mount(await vacancies(parseRoute("/vacancies", query), (update) => { refresh = update; }));
  };
  const rows = () => [...document.querySelectorAll<HTMLAnchorElement>(".split-row")];
  const shown = () => [...document.querySelectorAll<HTMLElement>("article.card:not([hidden]) h2")].map((h) => h.textContent);
  const opened = () => document.querySelector(".split")!.classList.contains("open");

  it("без выбора открыта первая, на телефоне — список; строка открывает свою и пишет её в адрес", async () => {
    const navigate = vi.spyOn(app, "navigate");
    await open();
    expect(rows().map((r) => r.querySelector("b")!.textContent)).toEqual(["Первая", "Вторая"]);
    expect([shown(), opened()]).toEqual([["Первая"], false]);

    rows()[1].click();
    expect([shown(), opened()]).toEqual([["Вторая"], true]);
    expect(rows()[1].getAttribute("aria-current")).toBe("true");
    expect(navigate).toHaveBeenLastCalledWith("/vacancies?view=queued&id=2", { replace: false, render: false });
    expect(document.querySelector("article:not([hidden]) .facts")!.textContent).toContain("ФорматУдалённо");

    press("← К списку");
    expect(opened()).toBe(false);
    navigate.mockRestore();
  });

  it("адрес открывает нужную; ушедшая из списка сменяется следующей на её месте", async () => {
    await open("?id=1", a, b, { ...a, id: "3", title: "Третья" });
    expect(shown()).toEqual(["Первая"]);
    routes["GET /api/vacancies"] = [b, { ...a, id: "3", title: "Третья" }];
    await refresh(new AbortController().signal);
    expect(shown()).toEqual(["Вторая"]);
    expect(rows()).toHaveLength(2);
  });

  it("причина спрашивается после «Пропустить…», черновик переживает переход к другой и обновление", async () => {
    await open("?id=1");
    const reason = () => document.querySelector<HTMLInputElement>('article:not([hidden]) [aria-label="Причина пропуска"]')!;
    expect(reason().hidden).toBe(true);
    press("Пропустить…", document.querySelector("article:not([hidden])")!);
    expect(reason().hidden).toBe(false);
    reason().value = "далеко";
    rows()[1].click();
    routes["GET /api/vacancies"] = [{ ...a, score: 77 }, b];
    await refresh(new AbortController().signal);
    rows()[0].click();
    expect([reason().value, reason().hidden]).toEqual(["далеко", false]);
  });

  it("решённая гаснет в списке, отмена возвращает", async () => {
    await open("?id=1");
    routes["POST /api/vacancies/1/status"] = {};
    press("Пропустить", document.querySelector("article:not([hidden])")!);
    await vi.waitFor(() => expect(rows()[0].classList.contains("decided")).toBe(true));
    press("Отменить");
    await vi.waitFor(() => expect(rows()[0].classList.contains("decided")).toBe(false));
    expect(shown()).toEqual(["Первая"]);
  });
});

describe("Ответы работодателей", () => {
  const message: Dialog = { chatId: 7, messageId: 70, title: "Backend", company: "Acme", at: "2026-12-20T10:00:00Z", text: "Когда удобно созвониться?",
    kind: "Question", suggestedReply: "Завтра в 12:00" };
  const link: EmployerLink = { chatId: 7, title: "Backend", company: "Acme", key: "a/b", url: "https://forms.example/1", domain: "forms.example",
    kind: "Form", state: "Pending", quote: "Заполните анкету", detectedAt: "2026-12-20T10:00:00Z" };
  const open = async (messages: Dialog[], links: EmployerLink[] = [], query = "") => {
    routes["GET /api/dialogs"] = messages;
    routes["GET /api/dialogs/external-links"] = links;
    mount(await dialogs(parseRoute("/dialogs", query)));
  };

  it("по умолчанию — необработанные без отказов, ?filter=all — все", async () => {
    const rejection: Dialog = { ...message, chatId: 8, title: "Отказали", kind: "Rejection" };
    await open([message, rejection]);
    expect(sent.at(-1)!.path).toContain("handled=false");
    expect(document.querySelectorAll("article")).toHaveLength(1);

    document.body.replaceChildren();
    await open([message, rejection], [], "?filter=all");
    expect(sent.at(-1)!.path).not.toContain("handled=false");
    expect(document.querySelectorAll("article")).toHaveLength(2);
    // На отказ отвечать нечего
    expect(button("Копировать и открыть чат", document.querySelectorAll("article")[1])).toBeUndefined();
  });

  it("черновик с правкой копируется, чат открывается; на сервер ничего не уходит", async () => {
    await open([message]);
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue();
    const openWindow = vi.spyOn(window, "open").mockReturnValue(null);
    document.querySelector<HTMLTextAreaElement>("#reply-7")!.value = "В пятницу";
    press("Копировать и открыть чат");
    await vi.waitFor(() => expect(openWindow).toHaveBeenCalledWith("https://hh.ru/chat/7", "_blank", "noopener"));
    expect(writeText).toHaveBeenCalledWith("В пятницу");
    expect(posts()).toHaveLength(0);
  });

  it("подтверждение (#48): уходит поправленный текст с номером сообщения; до отправки можно отменить", async () => {
    await open([message]);
    const edit = (text: string) => { document.querySelector<HTMLTextAreaElement>("#reply-7")!.value = text; };
    edit("Удобно [время]");
    press("Подтвердить и отправить");
    await vi.waitFor(() => expect(card().textContent).toContain("замените заглушку [время]"));
    expect(posts()).toHaveLength(0);

    edit("В пятницу");
    routes["POST /api/dialogs/7/reply"] = { ...message, reply: "В пятницу", replyState: "Approved" };
    press("Подтвердить и отправить");
    await vi.waitFor(() => expect(card().textContent).toContain("ответ ждёт отправки"));
    expect(posts()).toEqual([{ method: "POST", path: "/api/dialogs/7/reply", body: { messageId: 70, text: "В пятницу" } }]);
    expect(document.querySelector<HTMLTextAreaElement>("#reply-7")!.readOnly).toBe(true);
    expect(button("Подтвердить и отправить")).toBeUndefined();

    routes["POST /api/dialogs/7/reply/cancel"] = { ...message, reply: "В пятницу", replyState: "None" };
    press("Отменить отправку");
    await vi.waitFor(() => expect(button("Подтвердить и отправить")).toBeDefined());
    expect(document.querySelector<HTMLTextAreaElement>("#reply-7")!.value).toBe("В пятницу");
  });

  it("не отправлен — причина видна, можно подтвердить снова; отправлен — кнопки нет", async () => {
    await open([{ ...message, reply: "Да", replyState: "Failed", replyError: "переписка закрыта" }]);
    expect(card().textContent).toContain("Ответ не отправлен: переписка закрыта");
    expect(button("Подтвердить и отправить")).toBeDefined();
    document.body.replaceChildren();
    await open([{ ...message, reply: "Да", replyState: "Sent" }]);
    expect(button("Подтвердить и отправить")).toBeUndefined();
  });

  it("«Обработано» отмечает сообщение, при ошибке кнопка остаётся", async () => {
    await open([message]);
    routes["POST /api/dialogs/7/handled"] = 500;
    press("Обработано");
    await vi.waitFor(() => expect(status().className).toBe("error"));
    expect(card().classList.contains("decided")).toBe(false);

    routes["POST /api/dialogs/7/handled"] = {};
    await vi.waitFor(() => expect(button("Обработано")!.disabled).toBe(false));
    press("Обработано");
    await vi.waitFor(() => expect(card().classList.contains("decided")).toBe(true));
    expect(button("Обработано")).toBeUndefined();
  });

  it("внешняя ссылка: решение уходит с ключом ссылки, раздел перерисовывается", async () => {
    await open([], [link, { ...link, key: "done", state: "Completed" }], "?tab=external");
    app.render = vi.fn(async () => {});
    routes["POST /api/dialogs/7/external-links/a%2Fb"] = { ...link, state: "Dismissed" };
    press("Не буду");
    await vi.waitFor(() => expect(app.render).toHaveBeenCalledOnce());
    expect(posts()).toEqual([{ method: "POST", path: "/api/dialogs/7/external-links/a%2Fb", body: { decision: "Dismiss" } }]);
    expect(document.body.textContent).toContain("Обработанные ссылки (1)");
  });

  it("чужие данные — без «Обработано» и решений по ссылкам", async () => {
    session.viewedUser = "u1";
    await open([message]);
    expect(button("Обработано")).toBeUndefined();
    expect(button("Подтвердить и отправить")).toBeUndefined();
    document.body.replaceChildren();
    await open([], [link], "?tab=external");
    expect(button("Заполнил")).toBeUndefined();
  });
});
