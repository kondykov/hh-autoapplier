import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { AppState } from "../src/core/state";
import { Logger } from "../src/infra/logger";
import { MemoryStorage } from "../src/infra/storage";
import { MARK_READ_LIMIT, MARK_READ_TTL_MS, MarkReadStep } from "../src/pages/mark-read-step";
import type { StepContext } from "../src/pages/step-context";

const CHATS = "https://spb.hh.ru/applicant/negotiations";
const chat = (id: number) => `https://spb.hh.ru/chat/${id}`;

// hh.ru: открытый чат перестаёт быть непрочитанным. load() — новая загрузка страницы: шаг создаётся заново
function setup(ids: number[], opts: { stuck?: number[]; broken?: boolean } = {}) {
  const unread = new Set(ids);
  const visited: string[] = [];
  const messages: string[] = [];
  let url = CHATS;
  const logger = new Logger();
  logger.addSink({ write: (m) => messages.push(m) });
  const storage = new MemoryStorage();
  const panel = { setStep: vi.fn(), setMarkingRead: vi.fn() };
  const captcha = { waitUntilClear: vi.fn(async () => false), consumeHit: vi.fn(() => false) };
  const state = new AppState();
  const reader = { unreadRejections: vi.fn(async (limit: number) => [...unread].slice(0, limit)) };
  const contextOf = (self: number) => ({
    state, storage, logger, panel, captcha, tab: { self, isOpen: async () => true },
    nav: { url: () => url, go: (to: string) => { visited.push(to); url = to; } },
  }) as unknown as StepContext;
  const load = (self = 1) => new MarkReadStep(contextOf(self), reader, async () => {
    if (opts.broken) return { ok: false };
    const id = Number(url.split("/").at(-1));
    if (!opts.stuck?.includes(id)) unread.delete(id);
    return { ok: false, closed: true };
  });
  // Пока есть переходы, страницы загружаются одна за другой
  const finish = async () => {
    for (let seen = 0; visited.length > seen;) {
      seen = visited.length;
      const done = load().resume();
      await vi.runAllTimersAsync();
      await done;
    }
  };
  return { load, finish, visited, messages, unread, panel, captcha, state, reader, storage, setUrl: (u: string) => (url = u) };
}

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

describe("MarkReadStep (#224)", () => {
  it("открывает отказы по одному и проверяет, что hh.ru их прочитал", async () => {
    const t = setup([1, 2, 3]);
    await t.load().toggle();
    expect(t.visited).toEqual([chat(1)]);
    await t.finish();
    expect(t.visited).toEqual([chat(1), chat(2), chat(3)]);
    expect(t.messages.at(-1)).toBe("Прочитано отказов: 3 из 3");
    expect(t.panel.setMarkingRead).toHaveBeenLastCalledWith(null);
    expect(await t.load().resume()).toBe(false);
  });

  it("чат остался непрочитанным — так и сказано", async () => {
    const t = setup([1, 2], { stuck: [2] });
    await t.load().toggle();
    await t.finish();
    expect(t.messages.at(-1)).toBe("Прочитано отказов: 1 из 2");
  });

  it("не больше лимита за нажатие, про остаток сказано", async () => {
    const t = setup(Array.from({ length: MARK_READ_LIMIT + 5 }, (_, i) => i + 1));
    await t.load().toggle();
    await t.finish();
    expect(t.visited).toHaveLength(MARK_READ_LIMIT);
    expect(t.unread.size).toBe(5);
    expect(t.messages.at(-1)).toContain("Отказы ещё есть");
  });

  it("второе нажатие останавливает: следующий чат не открывается", async () => {
    const t = setup([1, 2, 3]);
    await t.load().toggle();
    const page = t.load();
    const resumed = page.resume();
    await vi.advanceTimersByTimeAsync(1000);
    await page.toggle();
    await vi.runAllTimersAsync();
    await resumed;
    expect(t.visited).toEqual([chat(1)]);
    expect(t.messages.at(-1)).toBe("Отметка отказов остановлена, открыто чатов: 1");
  });

  it("капча: ждёт человека, следующий чат — только после неё", async () => {
    const t = setup([1, 2]);
    await t.load().toggle();
    let solve = (_: boolean) => {};
    t.captcha.waitUntilClear.mockImplementationOnce(() => new Promise<boolean>((r) => (solve = r)));
    const resumed = t.load().resume();
    await vi.advanceTimersByTimeAsync(120_000);
    expect(t.visited).toEqual([chat(1)]);
    solve(true);
    await vi.runAllTimersAsync();
    await resumed;
    expect(t.visited).toEqual([chat(1), chat(2)]);
  });

  it("hh.ru увёл на страницу капчи — работа продолжится после возврата в чат", async () => {
    const t = setup([1]);
    await t.load().toggle();
    t.setUrl("https://hh.ru/account/captcha");
    t.captcha.consumeHit.mockReturnValueOnce(true);
    expect(await t.load().resume()).toBe(true);
    t.setUrl(chat(1));
    await t.finish();
    expect(t.messages.at(-1)).toBe("Прочитано отказов: 1 из 1");
  });

  it("человек ушёл на другую страницу — работа прервана", async () => {
    const t = setup([1, 2]);
    await t.load().toggle();
    t.setUrl("https://hh.ru/search/vacancy");
    expect(await t.load().resume()).toBe(false);
    t.setUrl(chat(1));
    expect(await t.load().resume()).toBe(false);
  });

  it("чаты не открываются — после трёх остановка", async () => {
    const t = setup([1, 2, 3, 4, 5], { broken: true });
    await t.load().toggle();
    await t.finish();
    expect(t.visited).toHaveLength(3);
    expect(t.messages.at(-1)).toContain("Чаты не открываются");
  });

  it("чужая вкладка и брошенная работа не продолжаются", async () => {
    const t = setup([1, 2]);
    await t.load().toggle();
    expect(await t.load(2).resume()).toBe(false);
    await t.load(2).toggle();
    expect(t.messages.at(-1)).toContain("в другой вкладке");
    vi.setSystemTime(Date.now() + MARK_READ_TTL_MS + 1);
    expect(await t.load().resume()).toBe(false);
  });

  it("идёт очередь или отказов нет — ничего не открывается", async () => {
    const t = setup([]);
    await t.load().toggle();
    expect(t.panel.setStep).toHaveBeenLastCalledWith("Непрочитанных отказов нет");
    t.unread.add(1);
    t.state.queueRunning = true;
    await t.load().toggle();
    expect(t.messages.at(-1)).toContain("Идёт очередь");
    expect(t.visited).toEqual([]);
  });
});
