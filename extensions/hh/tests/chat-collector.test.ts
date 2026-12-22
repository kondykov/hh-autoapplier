import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { DialogsResult, StatsResult } from "../src/api/client";
import { ChatCollector, COLLECT_MS, COLLECT_STATUS, isChatFetchRequest, withPageFallback } from "../src/background/chat-collector";
import { DEFAULT_CONFIG, type AppConfig } from "../src/core/config";
import type { DialogChat } from "../src/dialogs/chats";
import { MemoryStorage } from "../src/infra/storage";

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

const chat = (chatId: number, messageId: number, over: Partial<DialogChat> = {}): DialogChat =>
  ({ chatId, vacancyId: null, title: "C#", company: "Acme", state: "RESPONSE", messageId, text: "Когда?", at: "2026-12-22T10:00:00+03:00", fromEmployer: true, ...over });

function setup(config: Partial<AppConfig> = {}) {
  let now = Date.parse("2026-12-22T09:00:00Z");
  const list = [chat(1, 10), chat(2, 20, { state: "DISCARD" }), chat(3, 30, { fromEmployer: false })];
  const recent = vi.fn(async (_pages?: number, _days?: number, _now?: number) => list.map((c) => ({ ...c })));
  const history = vi.fn(async (_id: number) => [{ messageId: 1, text: "Здравствуйте", at: "2026-12-21T10:00:00+03:00", fromEmployer: false }]);
  const backend = {
    getStats: vi.fn(async (): Promise<StatsResult> => ({ ok: true, counts: {} })),
    importDialogs: vi.fn(async (chats: DialogChat[], _quiet?: boolean): Promise<DialogsResult> => ({ ok: true, result: { received: chats.length, newMessages: 1, rejected: 1, invited: 0,
      autoReplies: [{ chatId: 2, messageId: 20, vacancyId: null, title: "C#", company: "Acme" }] } })),
  };
  const storage = new MemoryStorage();
  const settings = { ...DEFAULT_CONFIG, server: { url: "http://127.0.0.1:8080", apiKey: "k" }, ...config };
  const tick = async () => {
    const done = new ChatCollector(storage, async () => settings, backend, () => ({ recent, history }), () => now).tick();
    await vi.runAllTimersAsync();
    await done;
  };
  return { tick, recent, history, backend, storage, list, pass: (ms: number) => (now += ms) };
}

describe("ChatCollector — автосбор чатов", () => {
  it("раз в полчаса; переписка — только у новых сообщений работодателя; «спасибо» не трогается", async () => {
    const s = setup();
    await s.tick();
    await s.tick();
    expect(s.recent).toHaveBeenCalledTimes(1);
    expect(s.recent.mock.calls[0][1]).toBe(30);
    expect(s.history.mock.calls).toEqual([[1]]);
    expect(s.backend.importDialogs.mock.calls[0][0].map((c) => c.history?.length)).toEqual([1, undefined, undefined]);
    // Без токена или доступа страница настроек сама не открывается
    expect(s.backend.importDialogs.mock.calls[0][1]).toBe(true);
    expect(await s.storage.get(COLLECT_STATUS, null)).toMatchObject({ newMessages: 1 });

    s.pass(COLLECT_MS * 1.31);
    await s.tick();
    expect(s.recent).toHaveBeenCalledTimes(2);
    expect(s.recent.mock.calls[1][1]).toBeLessThan(0.1);
    expect(s.history).toHaveBeenCalledTimes(1);

    s.list[0] = chat(1, 11);
    s.pass(COLLECT_MS * 1.31);
    await s.tick();
    expect(s.history).toHaveBeenCalledTimes(2);
  });

  it.each([["выключен", { autoChatSync: false }], ["нет токена", { server: { url: "http://127.0.0.1:8080", apiKey: "" } }]])("%s — ничего не запрашивает", async (_n, config) => {
    const s = setup(config);
    await s.tick();
    expect(s.backend.getStats).not.toHaveBeenCalled();
    expect(s.recent).not.toHaveBeenCalled();
  });

  it("сервер недоступен — hh.ru не трогает и пробует снова сразу, как сервер вернулся", async () => {
    const s = setup();
    s.backend.getStats.mockResolvedValueOnce({ ok: false, status: 0, error: "нет связи" });
    await s.tick();
    expect(s.recent).not.toHaveBeenCalled();
    await s.tick();
    expect(s.recent).toHaveBeenCalledTimes(1);
  });

  it("hh.ru отказал — ошибка видна, следующий сбор берёт и пропущенное", async () => {
    const s = setup();
    await s.tick();
    s.pass(COLLECT_MS * 1.31);
    s.recent.mockRejectedValueOnce(new Error("hh.ru ответил 403"));
    await s.tick();
    expect(await s.storage.get(COLLECT_STATUS, null)).toMatchObject({ error: expect.stringContaining("403") });
    await s.tick();
    expect(s.recent).toHaveBeenCalledTimes(2);
    s.pass(COLLECT_MS * 1.31);
    await s.tick();
    expect(s.recent.mock.calls[2][1]! * 24 * 60).toBeGreaterThan(60 + 78);
  });

  it("запрос из фона не прошёл — через вкладку hh.ru; страница читает только API чатов", async () => {
    const direct = vi.fn(async () => { throw new Error("hh.ru ответил 403"); });
    expect(await withPageFallback(direct, async () => "json")("u")).toBe("json");
    await expect(withPageFallback(direct, direct)("u")).rejects.toThrow("403");
    expect(isChatFetchRequest({ type: "hh-chat-fetch", url: "https://chatik.hh.ru/chatik/api/chats?x=1" })).toBe(true);
    expect(isChatFetchRequest({ type: "hh-chat-fetch", url: "https://hh.ru/account" })).toBe(false);
  });
});
