import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { Logger } from "../src/infra/logger";
import { RejectStep } from "../src/pages/reject-step";
import type { StepContext } from "../src/pages/step-context";
import type { DialogChat } from "../src/dialogs/chats";
import { isRejection } from "../src/rejects/matcher";
import { openNextRejection } from "../src/rejects/runner";

const REJECT = "К сожалению, мы выбрали другого кандидата";

// Значок чата в списке; link — ссылка на чат вокруг него. Каждый вызов — новые DOM-элементы, как при перерисовке списка
function renderList(chats: { link?: string; text?: string }[]) {
  document.body.innerHTML = chats
    .map(({ link, text = REJECT }) => {
      const badge = `<div data-qa="chatik-info-badges">${text}</div>`;
      return link ? `<a href="${link}">${badge}</a>` : `<div>${badge}</div>`;
    })
    .join("");
  const opened: string[] = [];
  for (const [i, badge] of Array.from(document.querySelectorAll<HTMLElement>('[data-qa="chatik-info-badges"]')).entries())
    badge.addEventListener("click", () => opened.push(chats[i].link ?? String(i)));
  return opened;
}

describe("openNextRejection", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const next = async () => {
    const result = openNextRejection(new Logger());
    await vi.runAllTimersAsync();
    return result;
  };

  // Ключи живут в модуле, пока жива страница: у каждого теста свои чаты
  it("перерисовка списка — тот же чат не открывается снова", async () => {
    const opened = renderList([{ link: "/chat/1001" }]);
    expect(await next()).toBe(true);
    expect(opened).toEqual(["/chat/1001"]);

    const redrawn = renderList([{ link: "/chat/1001?hhtmFrom=list" }]);
    expect(await next()).toBe(false);
    expect(redrawn).toEqual([]);
  });

  it("одинаковый текст в разных чатах — открываются оба", async () => {
    renderList([{ link: "/chat/2001" }, { link: "/chat/2002" }]);
    expect(await next()).toBe(true);

    const redrawn = renderList([{ link: "/chat/2001" }, { link: "/chat/2002" }]);
    expect(await next()).toBe(true);
    expect(redrawn).toEqual(["/chat/2002"]);
  });

  it("без ссылки на чат — определяется по тексту значка", async () => {
    const text = `${REJECT} — без ссылки`;
    renderList([{ text }]);
    expect(await next()).toBe(true);

    const redrawn = renderList([{ text }]);
    expect(await next()).toBe(false);
    expect(redrawn).toEqual([]);
  });

  it("фильтр «непрочитанные» включается один раз, повторный проход его не выключает (#181)", async () => {
    renderList([]);
    document.body.insertAdjacentHTML("afterbegin", `<input type="checkbox" data-qa="chatik-checkbox-only-unread">`);
    const filter = document.querySelector<HTMLInputElement>("input")!;
    await next();
    expect(filter.checked).toBe(true);
    await next();
    expect(filter.checked).toBe(true);
  });

  it("не отказ — не открывается", async () => {
    const opened = renderList([{ link: "/chat/3001", text: "Приглашаем на интервью" }]);
    expect(await next()).toBe(false);
    expect(opened).toEqual([]);
  });
});

describe("isRejection (#204)", () => {
  it.each([
    "Спасибо за отклик! Когда вам удобно созвониться?",
    "Добрый день! Спасибо за отклик, пришлите ваш телеграм",
    "Мы свяжемся с вами завтра в 15:00, подтвердите время",
    "Спасибо за отклик. Приглашаем вас на интервью",
    "К сожалению, не дозвонились до вас, перезвоните нам",
    "Эта вакансия закрыта, но есть похожая. Вам интересно?",
    "Не отказывайтесь от нашего предложения",
    "Здравствуйте, меня зовут Анна",
    "",
  ])("не отказ: %s", (text) => expect(isRejection(text)).toBe(false));

  it.each([
    "К сожалению, мы выбрали другого кандидата",
    "Спасибо за интерес к вакансии. К сожалению, сейчас мы не готовы пригласить вас на следующий этап",
    "Большое спасибо за отклик. Мы внимательно изучили резюме и пока не готовы пригласить Вас на собеседование",
    "Ваш опыт не подходит под требования",
    "Вакансия закрыта. Спасибо!",
    "Мы приняли решение не продолжать общение, добавим вас в кадровый резерв",
    "Мы вынуждены вам отказать",
    "Отказ",
    "Спасибо за отклик! Если ваш опыт нас заинтересует, мы свяжемся с вами",
  ])("отказ или автоответ: %s", (text) => expect(isRejection(text)).toBe(true));

  it("состояние от hh.ru важнее текста", () => {
    expect(isRejection("Будем рады видеть вас снова?", "DISCARD")).toBe(true);
    expect(isRejection("Спасибо за отклик!", "INVITATION")).toBe(false);
    expect(isRejection("Спасибо за отклик!", "RESPONSE")).toBe(true);
  });
});

describe("RejectStep: состояние откликов hh.ru (#204)", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const chat = (chatId: number, over: Partial<DialogChat>): DialogChat =>
    ({ chatId, vacancyId: "1", title: "", company: "", state: "RESPONSE", messageId: 1, text: "", at: "2026-12-22T10:00:00+03:00", fromEmployer: true, ...over });

  const step = (recent: () => Promise<DialogChat[]>) => new RejectStep({
    logger: new Logger(), panel: { setStep: vi.fn(), setRejectActive: vi.fn() }, nav: { url: () => "https://hh.ru/applicant/negotiations" },
  } as unknown as StepContext, { recent });

  it("открываются только отказы, список чатов запрашивается один раз за проход", async () => {
    const opened = renderList([{ link: "/chat/4001", text: "1" }, { link: "/chat/4002", text: "1" }, { link: "/chat/4003", text: "1" }]);
    const recent = vi.fn(async () => [
      chat(4001, { state: "INVITATION", text: "Спасибо за отклик" }), chat(4002, { state: "DISCARD", text: "Всего доброго" }), chat(4003, { text: "Когда удобно?" }),
    ]);
    const done = step(recent).toggleAuto();
    await vi.runAllTimersAsync();
    await done;
    expect(opened).toEqual(["/chat/4002"]);
    expect(recent).toHaveBeenCalledTimes(1);
  });

  it("список не получен — решает текст", async () => {
    const opened = renderList([{ link: "/chat/5001" }, { link: "/chat/5002", text: "Спасибо за отклик, напишите нам" }]);
    const done = step(async () => { throw new Error("hh.ru ответил 503"); }).toggleAuto();
    await vi.runAllTimersAsync();
    await done;
    expect(opened).toEqual(["/chat/5001"]);
  });
});
