// Переключения без скачков: нажатый фильтр, прокрутка и фокус остаются на месте, итог действия гаснет сам
import { Chips, el } from "@hh-autoapplier/ui";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { dashboard } from "../src/pages/dashboard";
import { session, setStatus } from "../src/state";
import { steady, usedControl } from "../src/steady";

let scrollTo: ReturnType<typeof vi.spyOn>;
beforeEach(() => { scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => {}); });
afterEach(() => {
  document.body.replaceChildren();
  session.me = null;
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  vi.useRealTimers();
});

const chips = (top: number, count: number) => {
  const node = Chips([{ value: "hh", label: `hh.ru ${count}` }, { value: "habr", label: `Хабр ${count}` }], "hh", () => {});
  node.querySelectorAll("button").forEach((b) => { b.getBoundingClientRect = () => ({ top }) as DOMRect; });
  return node;
};

it("после перерисовки страница прокручена так, что нажатый чип там же; фокус — на нём", () => {
  const root = el("div", {}, chips(400, 1));
  document.body.append(root);
  const old = root.querySelectorAll("button")[1];
  old.focus();
  old.click();
  expect(usedControl()).toBe(true);
  // Число в подписи поменялось, а сам чип уехал на 150 px вниз
  steady(root, () => root.replaceChildren(chips(550, 27)));
  const now = root.querySelectorAll("button")[1];
  expect(now).not.toBe(old);
  expect(document.activeElement).toBe(now);
  expect(scrollTo).toHaveBeenCalledWith(0, 150);
});

it("обычная ссылка — не переключатель, «Показать ещё» оставляет страницу на месте", () => {
  const link = el("a", { href: "#x", textContent: "Вакансия" }), more = el("a", { href: "#y", "data-stay": "", textContent: "Показать ещё" });
  document.body.append(link, more);
  link.click();
  expect(usedControl()).toBe(false);
  more.click();
  expect(usedControl()).toBe(true);
});

it("сводка: пока грузится другой сайт, прежние числа остаются на экране", async () => {
  const totals = { collected: 5, sent: 3, rejected: 1, invited: 1, interviews: 0, prevCollected: 0, prevSent: 0, prevInterviews: 0 };
  const data = { period: 30, source: "all", totals, funnel: [], reasons: [], bySearch: [], competition: [], chats: {}, llm: { limit: 0, used: 0 }, series: { points: [] }, from: "2026-11-25", to: "2026-12-24", bySource: [] };
  let release = () => {};
  let wait: Promise<void> | null = null;
  vi.stubGlobal("fetch", vi.fn(async (url: string) => {
    if (!url.includes("/api/dashboard")) return new Response("[]");
    await wait;
    return new Response(JSON.stringify(data));
  }));
  const root = await dashboard();
  document.body.append(root);
  const body = root.querySelector(".dash-body")!;
  const text = body.textContent;
  wait = new Promise((resolve) => { release = resolve; });
  [...root.querySelectorAll("button")].find((b) => b.textContent === "Хабр Карьера")!.click();
  expect([body.isConnected, body.textContent, body.getAttribute("aria-busy")]).toEqual([true, text, "true"]);
  release();
  await vi.waitFor(() => expect(body.isConnected).toBe(false));
  expect(root.querySelector(".dash-body")!.hasAttribute("aria-busy")).toBe(false);
});

it("итог действия гаснет через 6 с, ошибка и ход остаются", () => {
  vi.useFakeTimers();
  const status = el("span", { id: "status" });
  document.body.append(status);
  for (const [text, error, left] of [["Сохранено", false, ""], ["сервер ответил 500", true, "сервер ответил 500"], ["Проверяем LLM…", false, "Проверяем LLM…"]] as const) {
    setStatus(text, error);
    expect(status.textContent).toBe(text);
    vi.advanceTimersByTime(6_000);
    expect(status.textContent).toBe(left);
  }
});
