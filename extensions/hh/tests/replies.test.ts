import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { PendingReply } from "../src/api/client";
import { JOB_TIMEOUT_MS, ReplyCourier } from "../src/background/replies";
import { DEFAULT_CONFIG, type AppConfig } from "../src/core/config";
import type { ChatHistoryMessage, ChatState } from "../src/dialogs/chats";
import { deliverReply, type DeliveryDeps } from "../src/dialogs/delivery";
import { MemoryStorage } from "../src/infra/storage";

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

const run = async <T>(promise: Promise<T>) => {
  await vi.runAllTimersAsync();
  return promise;
};

describe("deliverReply — подтверждённый ответ в открытом чате (#48)", () => {
  const JOB = { chatId: 5, messageId: 100 };
  const message = (messageId: number, text: string, fromEmployer: boolean): ChatHistoryMessage =>
    ({ messageId, text, fromEmployer, at: new Date(Date.UTC(2026, 11, 22, 0, messageId - 90)).toISOString() });
  const question = message(100, "Есть опыт?", true);

  // Чат-двойник: send дописывает сообщение, как hh.ru
  function chat(history: ChatHistoryMessage[] = [question], over: Partial<DeliveryDeps> = {}, write: ChatState["write"] = { canWrite: true, reason: null }) {
    return {
      url: () => "https://tver.hh.ru/chat/5",
      chat: vi.fn(async (): Promise<ChatState> => ({ write, history: [...history] })),
      ready: vi.fn(async () => ({ ok: true as const })),
      claim: vi.fn(async (): Promise<{ text: string } | { error: string }> => ({ text: "Да,\n7 лет" })),
      send: vi.fn(async (text: string) => {
        history.push(message(101, text.replace("\n", " "), false));
        return { ok: true as const };
      }),
      ...over,
    };
  }

  it("забирает текст, отправляет его и убеждается, что он появился в чате", async () => {
    const d = chat();
    expect(await run(deliverReply(JOB, d))).toEqual({ ok: true });
    expect(d.send).toHaveBeenCalledTimes(1);
    expect(d.send).toHaveBeenCalledWith("Да,\n7 лет");
  });

  it.each([
    ["чужой чат", chat(undefined, { url: () => "https://hh.ru/chat/55" }), true],
    ["переписка закрыта", chat(undefined, {}, { canWrite: false, reason: "DISABLED_BY_EMPLOYER" }), undefined],
    ["работодатель написал ещё", chat([question, message(102, "Уже не нужно", true)]), undefined],
    ["уже ответили сами", chat([question, message(102, "Да", false)]), undefined],
    ["переписку не проверить", chat([]), true],
    ["hh.ru не отвечает", chat(undefined, { chat: vi.fn(async () => { throw new Error("500"); }) }), true],
    ["поле не появилось", chat(undefined, { ready: vi.fn(async () => ({ ok: false as const, error: "поле сообщения не найдено", closed: false })) as never }), true],
  ])("%s — текст не забирается и ничего не пишется", async (_name, d, retry) => {
    const outcome = await run(deliverReply(JOB, d));
    expect(outcome.ok).toBe(false);
    expect(outcome.ok ? undefined : outcome.retry || undefined).toBe(retry);
    expect(d.claim).not.toHaveBeenCalled();
    expect(d.send).not.toHaveBeenCalled();
  });

  it.each([
    ["чат не открылся", chat(undefined, { url: () => "https://hh.ru/chat/55" }), 1],
    ["поле не появилось", chat(undefined, { ready: vi.fn(async () => ({ ok: false as const, error: "поле сообщения не найдено", closed: false })) as never }), 1],
    ["сообщения не видно", chat(undefined, { send: vi.fn(async () => ({ ok: true as const })) }), 1],
    ["переписка закрыта", chat(undefined, { ready: vi.fn(async () => ({ ok: false as const, error: "переписка недоступна", closed: true })) as never }), 0],
    ["работодатель написал ещё", chat([question, message(102, "Уже не нужно", true)]), 0],
    ["ушло", chat(), 0],
  ])("%s — снимков страницы: %i (#206)", async (_name, d, count) => {
    const snapshot = vi.fn(async () => {});
    await run(deliverReply(JOB, { ...d, snapshot }));
    expect(snapshot).toHaveBeenCalledTimes(count);
  });

  it("отменили в последний момент — не пишется", async () => {
    const d = chat(undefined, { claim: vi.fn(async () => ({ error: "Ответ не ждёт отправки" })) });
    expect(await run(deliverReply(JOB, d))).toEqual({ ok: false, error: "Ответ не ждёт отправки" });
    expect(d.send).not.toHaveBeenCalled();
  });

  it("поле очистилось, а сообщения в чате нет — не успех и не повтор", async () => {
    const outcome = await run(deliverReply(JOB, chat(undefined, { send: vi.fn(async () => ({ ok: true as const })) })));
    expect(outcome).toEqual({ ok: false, error: expect.stringContaining("проверьте чат") });
  });
});

describe("ReplyCourier — фон (#48)", () => {
  const reply = (chatId: number): PendingReply => ({ chatId, messageId: chatId * 10, title: "C#", company: "Acme" });
  const ENABLED: AppConfig = { ...DEFAULT_CONFIG, submitMode: "auto", server: { url: "http://127.0.0.1:8080", apiKey: "k" } };

  function setup(pending: PendingReply[], config: Partial<AppConfig> = {}) {
    let now = 1_000_000;
    const opened: string[] = [];
    const alive = new Set<number>();
    const backend = {
      getPendingReplies: vi.fn(async (): Promise<PendingReply[] | null> => pending),
      claimReply: vi.fn(async () => ({ text: "Да" })),
      reportReply: vi.fn(async (_c: number, _m: number, _sent: boolean, _error?: string): Promise<{ ok: true } | { ok: false; error: string }> => ({ ok: true })),
    };
    const tabs = {
      open: vi.fn(async (url: string) => { opened.push(url); alive.add(opened.length); return opened.length; }),
      isOpen: async (id: number) => alive.has(id),
      close: vi.fn(async (id: number) => { alive.delete(id); }),
    };
    const settings = { ...ENABLED, ...config };
    const storage = new MemoryStorage();
    // Новый экземпляр — service worker проснулся заново
    const wake = () => new ReplyCourier(storage, async () => settings, backend, tabs, () => now);
    return { wake, backend, tabs, opened, settings, pending, pass: (ms: number) => (now += ms) };
  }

  it("по одному чату: вкладка, текст один раз, итог на сервер, вкладка закрыта", async () => {
    const s = setup([reply(1), reply(2)]);
    const courier = s.wake();
    await courier.poll();
    await courier.poll();
    expect(s.opened).toEqual(["https://hh.ru/chat/1"]);

    expect(await courier.handle({ type: "hh-reply", step: "job" }, 1)).toEqual({ job: { chatId: 1, messageId: 10 } });
    // Обычная вкладка с чатом: задания нет, текст не получить
    expect(await courier.handle({ type: "hh-reply", step: "job" }, 77)).toEqual({ job: null });
    expect(await courier.handle({ type: "hh-reply", step: "claim" }, 77)).toHaveProperty("error");

    expect(await s.wake().handle({ type: "hh-reply", step: "claim" }, 1)).toEqual({ text: "Да" });
    expect(await courier.handle({ type: "hh-reply", step: "claim" }, 1)).toHaveProperty("error");
    // Страница перезагрузилась после выдачи текста — второй раз не отправляет
    expect(await courier.handle({ type: "hh-reply", step: "job" }, 1)).toEqual({ job: "busy" });

    await courier.handle({ type: "hh-reply", step: "done", outcome: { ok: true } }, 1);
    expect(s.backend.claimReply).toHaveBeenCalledTimes(1);
    expect(s.backend.reportReply.mock.calls).toEqual([[1, 10, true, undefined]]);
    expect(s.tabs.close).toHaveBeenCalledWith(1);

    s.pending.shift();
    await courier.poll();
    expect(s.opened.at(-1)).toBe("https://hh.ru/chat/2");
  });

  it.each([
    ["пробный режим", { submitMode: "dry" as const }],
    ["выключено в настройках", { sendApprovedReplies: false }],
    ["нет токена", { server: { url: "http://127.0.0.1:8080", apiKey: "" } }],
  ])("%s — сервер не спрашивается, чат не открывается", async (_name, config) => {
    const s = setup([reply(1)], config);
    await s.wake().poll();
    expect(s.backend.getPendingReplies).not.toHaveBeenCalled();
    expect(s.opened).toEqual([]);
  });

  it("пробный режим включили, пока открывался чат, — текст не отдаётся", async () => {
    const s = setup([reply(1)]);
    const courier = s.wake();
    await courier.poll();
    s.settings.submitMode = "dry";
    expect(await courier.handle({ type: "hh-reply", step: "claim" }, 1)).toHaveProperty("error");
    expect(s.backend.claimReply).not.toHaveBeenCalled();
  });

  it("чат не открывается — три повтора с паузами, потом ошибка на сервер", async () => {
    const s = setup([reply(1)]);
    const courier = s.wake();
    const fail = (tab: number) => courier.handle({ type: "hh-reply", step: "done", outcome: { ok: false, error: "чат не открылся", retry: true } }, tab);
    for (const [i, delay] of [60_000, 300_000, 900_000].entries()) {
      await courier.poll();
      await fail(i + 1);
      await courier.poll();
      expect(s.opened).toHaveLength(i + 1);
      s.pass(delay);
    }
    expect(s.backend.reportReply).not.toHaveBeenCalled();
    await courier.poll();
    await fail(4);
    expect(s.backend.reportReply.mock.calls).toEqual([[1, 10, false, "чат не открылся"]]);
  });

  it("вкладка зависла после выдачи текста — не повторяется, итог «неизвестен»", async () => {
    const s = setup([reply(1)]);
    await s.wake().poll();
    await s.wake().handle({ type: "hh-reply", step: "claim" }, 1);
    s.pass(JOB_TIMEOUT_MS);
    s.pending.length = 0;
    await s.wake().poll();
    expect(s.backend.reportReply.mock.calls).toEqual([[1, 10, false, expect.stringContaining("неизвестен")]]);
    expect(s.tabs.close).toHaveBeenCalledWith(1);
    expect(s.opened).toHaveLength(1);
  });

  it("сервер не принял итог — повторяется только отчёт", async () => {
    const s = setup([reply(1)]);
    await s.wake().poll();
    await s.wake().handle({ type: "hh-reply", step: "claim" }, 1);
    s.backend.reportReply.mockResolvedValueOnce({ ok: false, error: "нет связи" });
    await s.wake().handle({ type: "hh-reply", step: "done", outcome: { ok: true } }, 1);
    s.pending.length = 0;
    await s.wake().poll();
    expect(s.backend.reportReply.mock.calls).toEqual([[1, 10, true, undefined], [1, 10, true, undefined]]);
    expect(s.opened).toHaveLength(1);
  });

  it("страница спросила задание раньше, чем оно записано, — дожидается", async () => {
    const s = setup([reply(1)]);
    const courier = s.wake();
    let asked: Promise<unknown> | undefined;
    s.tabs.open.mockImplementationOnce(async () => {
      asked = Promise.resolve().then(() => courier.handle({ type: "hh-reply", step: "job" }, 9));
      await Promise.resolve();
      return 9;
    });
    await courier.poll();
    expect(await asked).toEqual({ job: { chatId: 1, messageId: 10 } });
  });
});
