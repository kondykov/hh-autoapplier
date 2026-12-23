import { nodes } from "@hh-autoapplier/ui";
import { afterEach, expect, it, vi } from "vitest";
import type { Vacancy } from "../src/api/types";
import { startLiveRefresh, type RefreshView } from "../src/live-refresh";
import { review } from "../src/pages/review";
import { vacancies } from "../src/pages/vacancies";
import { parseRoute } from "../src/router";
import { session } from "../src/state";

const vacancy: Vacancy = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Review" };
const json = (value: unknown) => new Response(JSON.stringify(value));

afterEach(() => {
  session.viewedUser = null;
  document.body.replaceChildren();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

async function mountReview(fetchMock: ReturnType<typeof vi.fn>) {
  vi.stubGlobal("fetch", fetchMock);
  let refresh!: RefreshView;
  const content = await review(parseRoute("/review"), (update) => { refresh = update; });
  document.body.append(...nodes(content));
  return refresh;
}

it("показывает готовое письмо, модель и ответы анкеты в открытой карточке", async () => {
  const withLetter = { ...vacancy, coverLetter: "Готовое письмо", coverLetterModel: "Gemini",
    questions: [{ type: "Text", question: "Опыт?", options: [], answer: ["Три года"] }] };
  const refresh = await mountReview(vi.fn().mockResolvedValueOnce(json([vacancy])).mockResolvedValueOnce(json([withLetter])));
  const before = document.querySelector<HTMLTextAreaElement>("#letter-42")!;
  expect(before.value).toBe("");
  expect(await refresh(new AbortController().signal)).toBe(true);
  expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.value).toBe("Готовое письмо");
  expect(document.querySelector('label[for="letter-42"]')?.closest(".paper-note")?.textContent).toContain("Gemini");
  expect(document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value).toBe("Три года");
});

it("сохраняет черновик, ответ, раскрытие и фокус, предлагая версию сервера отдельно", async () => {
  const questions = [{ type: "Text", question: "Опыт?", options: [], answer: ["Старый ответ"] }];
  const initial = { ...vacancy, coverLetter: "Старое письмо", questions };
  const updated = { ...vacancy, coverLetter: "Новое письмо", questions: [{ ...questions[0], answer: ["Новый ответ"] }] };
  const refresh = await mountReview(vi.fn().mockResolvedValueOnce(json([initial])).mockResolvedValueOnce(json([updated])));
  const letter = document.querySelector<HTMLTextAreaElement>("#letter-42")!;
  letter.value = "Мой черновик";
  letter.focus();
  letter.setSelectionRange(1, 4);
  document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value = "Мой ответ";
  const description = () => [...document.querySelectorAll<HTMLDetailsElement>("article details")].find((d) => d.textContent!.startsWith("Описание"))!;
  expect(description().open).toBe(true);
  description().open = false;

  await refresh(new AbortController().signal);
  const current = document.querySelector<HTMLTextAreaElement>("#letter-42")!;
  expect(current.value).toBe("Мой черновик");
  expect(document.activeElement).toBe(current);
  expect([current.selectionStart, current.selectionEnd]).toEqual([1, 4]);
  expect(document.querySelector<HTMLTextAreaElement>("#answer-42-0")!.value).toBe("Мой ответ");
  expect(description().open).toBe(false);
  expect(document.body.textContent).toContain("Письмо с сервера");
  const useServer = [...document.querySelectorAll("button")].find((button) => button.textContent === "Подставить версию с сервера")!;
  useServer.click();
  expect(current.value).toBe("Новое письмо");
});

// #202: и вариант, и свой текст к нему переживают обновление, поле текста остаётся видимым
it("сохраняет выбранный «Свой вариант» и его текст", async () => {
  const questions = [{ type: "Radio", question: "Откуда?", options: ["Друзья", "Свой вариант"], answer: ["Друзья"], ownOption: "Свой вариант" }];
  const refresh = await mountReview(vi.fn().mockResolvedValueOnce(json([{ ...vacancy, questions }])).mockResolvedValueOnce(json([{ ...vacancy, questions, score: 70 }])));
  document.querySelector<HTMLSelectElement>("#answer-42-0")!.value = "Свой вариант";
  document.querySelector<HTMLTextAreaElement>("#answer-42-0-own")!.value = "с конференции";

  await refresh(new AbortController().signal);
  expect(document.querySelector<HTMLSelectElement>("#answer-42-0")!.value).toBe("Свой вариант");
  const own = document.querySelector<HTMLTextAreaElement>("#answer-42-0-own")!;
  expect([own.value, own.hidden]).toEqual(["с конференции", false]);
});

// #186: живое обновление по другому полю не предлагает «версию с сервера» с тем же старым письмом
it("не предлагает письмо с сервера, если на сервере изменилось другое поле", async () => {
  const initial = { ...vacancy, coverLetter: "Письмо A" };
  const updated = { ...initial, score: 70 };
  const refresh = await mountReview(vi.fn().mockResolvedValueOnce(json([initial])).mockResolvedValueOnce(json([updated])));
  document.querySelector<HTMLTextAreaElement>("#letter-42")!.value = "Моя правка";

  expect(await refresh(new AbortController().signal)).toBe(true);
  expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.value).toBe("Моя правка");
  expect(document.body.textContent).not.toContain("Письмо с сервера");
});

it("отражает уход с проверки и сохраняет несохранённый черновик до закрытия карточки", async () => {
  const refresh = await mountReview(vi.fn().mockResolvedValueOnce(json([vacancy])).mockResolvedValueOnce(json([])));
  document.querySelector<HTMLTextAreaElement>("#letter-42")!.value = "Черновик";
  expect(await refresh(new AbortController().signal)).toBe(true);
  expect(document.body.textContent).toContain("Сейчас ничего не ждёт решения");
  expect(document.body.textContent).toContain("Карточка вышла из этого списка");
  expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.value).toBe("Черновик");
  expect(document.querySelector<HTMLButtonElement>('[data-key="approve"]')!.disabled).toBe(true);
  [...document.querySelectorAll("button")].find((button) => button.textContent === "Закрыть карточку")!.click();
  expect(document.querySelector("article")).toBeNull();
  expect(document.body.textContent).toContain("Все письма разобраны");
});

it("запаздывающий ответ опроса не возвращает кнопки уже одобренной карточке", async () => {
  let delayedResponse!: (value: Response) => void;
  const fetchMock = vi.fn().mockResolvedValueOnce(json([vacancy]))
    .mockImplementationOnce(() => new Promise((resolve) => { delayedResponse = resolve; }))
    .mockResolvedValueOnce(json({ status: "Queued" }));
  const refresh = await mountReview(fetchMock);
  const polling = refresh(new AbortController().signal);
  const card = document.querySelector("article")!;
  const approve = card.querySelector<HTMLButtonElement>('[data-key="approve"]')!;
  approve.click();
  await vi.waitFor(() => expect(card.classList.contains("decided")).toBe(true));

  delayedResponse(json([{ ...vacancy, coverLetter: "Запоздавшая версия" }]));
  await polling;
  expect(document.querySelector("article")).toBe(card);
  expect(approve.disabled).toBe(true);
  expect(card.textContent).toContain("одобрено, в очереди");
});

it("держит фильтры и страницу, показывая изменение статуса вакансии", async () => {
  const fetchMock = vi.fn().mockResolvedValueOnce(json([])).mockResolvedValueOnce(json([vacancy]))
    .mockResolvedValueOnce(json({ providers: [] })).mockResolvedValueOnce(json({})).mockResolvedValueOnce(json({})).mockResolvedValueOnce(json([{ ...vacancy, status: "Applied" }]));
  vi.stubGlobal("fetch", fetchMock);
  let refresh!: RefreshView;
  const content = await vacancies(parseRoute("/vacancies", "?view=all&search=dotnet&skip=50"), (update) => { refresh = update; });
  document.body.append(...nodes(content));
  const tabs = document.querySelector(".views");
  await refresh(new AbortController().signal);
  expect(document.querySelector(".views")).toBe(tabs);
  expect(document.querySelector("article")?.textContent).toContain("отклик отправлен");
  expect(fetchMock.mock.calls[5][0]).toBe(fetchMock.mock.calls[1][0]);
  expect(fetchMock.mock.calls[5][0]).toContain("skip=50");
  expect(fetchMock.mock.calls[5][0]).toContain("search=dotnet");
});

it("отклоняет пришедший после смены пользователя ответ и читает обновления в новой области", async () => {
  const fetchMock = vi.fn().mockResolvedValueOnce(json([vacancy]));
  let oldResponse!: (value: Response) => void;
  fetchMock.mockImplementationOnce(() => new Promise((resolve) => { oldResponse = resolve; }));
  fetchMock.mockResolvedValueOnce(json([vacancy])).mockResolvedValueOnce(json([{ ...vacancy, coverLetter: "Письмо другого пользователя" }]));
  const original = await mountReview(fetchMock);
  const controller = new AbortController();
  const stale = original(controller.signal);
  controller.abort();
  session.viewedUser = "another-user";
  document.body.replaceChildren();
  const current = await mountReview(fetchMock);
  oldResponse(json([{ ...vacancy, coverLetter: "Старые данные" }]));
  await expect(stale).rejects.toMatchObject({ name: "AbortError" });
  await current(new AbortController().signal);
  expect(document.querySelector<HTMLTextAreaElement>("#letter-42")!.value).toBe("Письмо другого пользователя");
  expect(fetchMock.mock.calls[1][0]).not.toContain("userId");
  expect(fetchMock.mock.calls[3][0]).toContain("userId=another-user");
});

it("повторяет запрос после сетевого сбоя и останавливается после ухода со страницы", async () => {
  vi.useFakeTimers();
  vi.spyOn(document, "hidden", "get").mockReturnValue(false);
  const online = vi.spyOn(navigator, "onLine", "get").mockReturnValue(false);
  const refresh = vi.fn().mockRejectedValueOnce(new TypeError("network")).mockResolvedValueOnce(true);
  const changed = vi.fn();
  const stop = startLiveRefresh(refresh, changed, vi.fn());
  await vi.advanceTimersByTimeAsync(30_000);
  expect(refresh).not.toHaveBeenCalled();

  online.mockReturnValue(true);
  window.dispatchEvent(new Event("online"));
  await vi.advanceTimersByTimeAsync(15_000);
  expect(changed).toHaveBeenCalledOnce();
  expect(refresh).toHaveBeenCalledTimes(2);
  stop();
  expect(refresh.mock.calls[0][0].aborted).toBe(true);
  window.dispatchEvent(new Event("online"));
  await vi.advanceTimersByTimeAsync(30_000);
  expect(refresh).toHaveBeenCalledTimes(2);
});
