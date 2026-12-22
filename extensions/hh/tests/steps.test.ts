import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { AutoReply, ReportResult } from "../src/api/client";
import { API_VERSION, type ServerVersionResult } from "../src/api/version";
import type { ArchiveCheck } from "../src/apply/archive-check";
import type { ApplyResult } from "../src/apply/pipeline";
import type { ResponseProbe } from "../src/apply/response-probe";
import { DEFAULT_CONFIG, type AppConfig } from "../src/core/config";
import { DailyLimit } from "../src/core/daily-limit";
import { AppState, StateRepository, type Vacancy } from "../src/core/state";
import type { ChatHistoryMessage, DialogChat } from "../src/dialogs/chats";
import type { FailureInfo } from "../src/failures/recorder";
import { Logger } from "../src/infra/logger";
import { MemoryStorage } from "../src/infra/storage";
import { DialogStep } from "../src/pages/dialog-step";
import { QueueStep } from "../src/pages/queue-step";
import { SearchStep } from "../src/pages/search-step";
import { pickStep, type StepContext } from "../src/pages/step-context";
import { toStatusReport, type QueueItem } from "../src/queue/queue-mode";
import type { ImportCard } from "../src/search/vacancy-collector";
import { renderDelivered } from "./fixtures/delivered-page";
import { renderResponsePage } from "./fixtures/response-form";

const item = (id: string): QueueItem => ({ id, title: `Вакансия ${id}`, company: "Acme", resume: ".NET" });
const RESPONSE = (id: string) => `https://hh.ru/applicant/vacancy_response?vacancyId=${id}`;

// Контекст шага без браузера: навигация, панель, backend и конвейер — подменные
function context(opts: { url?: string; queue?: QueueItem[]; result?: ApplyResult; config?: Partial<AppConfig>; dailyLimit?: number; autoReplies?: AutoReply[]; tab?: number; tabOpen?: boolean } = {}) {
  let url = opts.url ?? "https://hh.ru/";
  const visited: string[] = [];
  const messages: string[] = [];
  const logger = new Logger();
  logger.addSink({ write: (m) => messages.push(m) });

  const ctx = {
    state: new AppState(),
    config: { ...DEFAULT_CONFIG, ...opts.config },
    storage: new MemoryStorage(),
    logger,
    limit: new DailyLimit(new MemoryStorage(), opts.dailyLimit ?? 10),
    panel: {
      setStep: vi.fn(),
      setQueueActive: vi.fn(),
      setQueueWaiting: vi.fn(),
      setRejectActive: vi.fn(),
    },
    backend: {
      getServerVersion: vi.fn(async (): Promise<ServerVersionResult> => ({ state: "compatible", server: { version: "0.1.0", commit: "abc1234", apiVersion: API_VERSION } })),
      getQueue: vi.fn(async () => ({ ok: true as const, items: opts.queue ?? [] })),
      getResumes: vi.fn(async () => ({ ok: true as const, resumes: [{ name: ".NET", match: "C# .NET" }] })),
      importVacancies: vi.fn(async (_search: string, _cards: ImportCard[]) => ({ ok: true as const, result: { received: 2, added: 2, queued: 1, skipped: 1, waiting: 0 } })),
      reportStatus: vi.fn(async () => ({ ok: true as const })),
      submitQuestionnaire: vi.fn(async () => ({ ok: true as const })),
      reportEvent: vi.fn(async () => ({ ok: true as const })),
      importDialogs: vi.fn(async (chats: DialogChat[]) => ({
        ok: true as const,
        result: { received: chats.length, newMessages: 1, rejected: 1, invited: 0, autoReplies: opts.autoReplies ?? [] },
      })),
      reportAutoReply: vi.fn(async (_chatId: number, _sent: boolean, _error?: string, _messageId?: number): Promise<ReportResult> => ({ ok: true })),
    },
    pipeline: {
      applyOnPage: vi.fn(async (_v: Vacancy) => opts.result ?? "success"),
      addLateLetter: vi.fn(async (_v: Vacancy) => {}),
    },
    captcha: { waitUntilClear: vi.fn(async () => false), consumeHit: vi.fn(() => false) },
    archive: { check: vi.fn(async (_id: string): Promise<ArchiveCheck> => ({ state: "open" })) },
    probe: { check: vi.fn(async (_id: string): Promise<ResponseProbe> => ({ state: "form" })) },
    nav: {
      url: () => url,
      go: vi.fn((to: string) => {
        visited.push(to);
        url = to;
      }),
    },
    tab: { self: opts.tab ?? null, isOpen: vi.fn(async () => opts.tabOpen ?? true) },
    failures: { save: vi.fn(async (_info: FailureInfo) => {}), keepSteps: vi.fn(async () => {}) },
    persist: vi.fn(async () => {}),
  } satisfies StepContext;
  return { ctx, visited, messages, setUrl: (u: string) => (url = u) };
}

const run = async (promise: Promise<unknown>) => {
  await vi.runAllTimersAsync();
  await promise;
};

beforeEach(() => vi.useFakeTimers());
afterEach(() => vi.useRealTimers());

describe("pickStep", () => {
  it("после загрузки страницы работу продолжает только очередь", () => {
    const { ctx } = context();
    const steps = [new QueueStep(ctx)];
    const state = new AppState();

    expect(pickStep(steps, "search", state)).toBeNull();
    state.queueRunning = true;
    expect(pickStep(steps, "search", state)?.name).toBe("очередь");
    expect(pickStep(steps, "unknown", state)?.name).toBe("очередь");
  });
});

describe("QueueStep", () => {
  it("запуск: открывает страницу отклика первой вакансии с match резюме сервера", async () => {
    const { ctx, visited } = context({ queue: [item("1"), item("2")] });

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueRunning).toBe(true);
    expect(ctx.state.queueCurrent).toMatchObject({ id: "1", resume: ".NET", resumeMatch: "C# .NET" });
    expect(visited).toEqual([RESPONSE("1")]);
  });

  it.each<[string, ServerVersionResult, string]>([
    ["другой контракт API", { state: "incompatible", server: { version: "9.0.0", commit: "def5678", apiVersion: API_VERSION + 1 } }, "несовместим"],
    ["версию получить не удалось", { state: "error", error: "сервер ответил 500" }, "Версия сервера недоступна"],
  ])("%s — очередь не запускается, вакансия не открывается (#77)", async (_name, version, text) => {
    const { ctx, visited, messages } = context({ queue: [item("1")] });
    ctx.backend.getServerVersion.mockResolvedValue(version);

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.backend.getQueue).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
    expect(messages.at(-1)).toContain(text);
  });

  it("сервер старой сборки без версии — предупреждение, очередь идёт (#77)", async () => {
    const { ctx, visited, messages } = context({ queue: [item("1")] });
    ctx.backend.getServerVersion.mockResolvedValue({ state: "unknown" });

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueRunning).toBe(true);
    expect(visited).toEqual([RESPONSE("1")]);
    expect(messages.some((m) => m.includes("Версия сервера неизвестна"))).toBe(true);
  });

  it("очередь остановили, пока ждали версию сервера, — вакансия не открывается (#77)", async () => {
    const { ctx, visited } = context({ queue: [item("1")] });
    ctx.backend.getServerVersion.mockImplementation(async () => {
      ctx.state.queueRunning = false;
      return { state: "compatible", server: { version: "0.1.0", commit: "abc1234", apiVersion: API_VERSION } };
    });

    await run(new QueueStep(ctx).toggle());

    expect(ctx.backend.getQueue).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
  });

  it("резюме с сервера недоступны — очередь останавливается, вакансия не открывается", async () => {
    const { ctx, visited, messages } = context({ queue: [item("1")] });
    ctx.backend.getResumes.mockResolvedValue({ ok: false, error: "сервер недоступен: timeout" } as never);

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueRunning).toBe(false);
    expect(visited).toEqual([]);
    expect(messages.at(-1)).toContain("Резюме с сервера недоступны");
  });

  it("пустая очередь и недоступный сервер останавливают режим", async () => {
    const empty = context({ queue: [] });
    await run(new QueueStep(empty.ctx).toggle());
    expect(empty.ctx.state.queueRunning).toBe(false);
    expect(empty.messages.at(-1)).toContain("Очередь пуста");

    const down = context();
    down.ctx.backend.getQueue.mockResolvedValue({ ok: false, error: "сервер недоступен: timeout" } as never);
    await run(new QueueStep(down.ctx).toggle());
    expect(down.ctx.state.queueRunning).toBe(false);
    expect(down.messages.at(-1)).toContain("сервер недоступен");
  });

  it("на странице отклика: исход уходит на сервер, затем следующая вакансия", async () => {
    const { ctx, visited } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "success", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: { ...item("1"), resumeMatch: "C# .NET", letter: "Письмо под вакансию" }, queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    const v = ctx.pipeline.applyOnPage.mock.calls[0][0];
    expect(v.resume).toBe(".NET");
    expect(v.resumeMatch).toBe("C# .NET");
    expect(v.letter).toBe("Письмо под вакансию");
    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null }, ".NET");
    expect(visited).toEqual([RESPONSE("2")]);
  });

  it("лимит за запуск: после N отправленных очередь останавливается сама", async () => {
    const { ctx, visited, messages } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "success", config: { submitMode: "auto", queueRunLimit: 1 } });

    await run(new QueueStep(ctx).toggle());
    expect(ctx.state.queueRunApplied).toBe(0);
    expect(visited).toEqual([RESPONSE("1")]);

    // Лимит запуска учитывает onSubmit конвейера в момент нажатия «Отправить» (#52)
    ctx.pipeline.applyOnPage.mockImplementation(async () => {
      ctx.state.queueRunApplied++;
      return "success";
    });
    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null }, ".NET");
    expect(ctx.state.queueRunApplied).toBe(1);
    expect(ctx.state.queueRunning).toBe(false);
    expect(visited).toEqual([RESPONSE("1")]);
    expect(messages.at(-1)).toContain("Лимит запуска: отправлено 1 из 1");
  });

  it("отклик ушёл, а очередь остановили или включили пробный режим — статус всё равно на сервер, дальше не идёт", async () => {
    const { ctx, visited } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "success", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });
    // Пока конвейер ждал подтверждения отклика, владелец остановил очередь и поставил галочку пробного режима
    ctx.pipeline.applyOnPage.mockImplementation(async () => {
      Object.assign(ctx.state, { queueRunning: false });
      ctx.config.submitMode = "dry";
      return "success";
    });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null }, ".NET");
    expect(visited).toEqual([]);
  });

  // #52: после «Отправить» hh.ru загрузил новую страницу раньше исхода — раньше это было Failed «форма не открылась»
  it("«Отправить» нажата, загрузилась другая страница без подтверждения — «не подтверждён», а не «форма не открылась»", async () => {
    document.body.innerHTML = "<main>Вакансия</main>";
    const { ctx, visited } = context({ url: "https://hh.ru/vacancy/1", queue: [item("1"), item("2")], config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true, queueSubmitted: "1" });

    await run(new QueueStep(ctx).resume());

    expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", toStatusReport("unclear"), ".NET");
    expect(ctx.state.queueSubmitted).toBeNull();
    expect(visited).toEqual([RESPONSE("2")]);
  });

  it("«Отправить» нажата, новая страница — «Вы откликнулись»: Applied", async () => {
    document.body.innerHTML = `<main><div data-qa="already-responded-text">Вы откликнулись</div></main>`;
    const { ctx } = context({ url: "https://hh.ru/vacancy/1", queue: [item("1")], config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true, queueSubmitted: "1" });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null }, ".NET");
  });

  // #169: hh.ru загрузил новую страницу раньше, чем пришёл исход, — число откликов терялось вместе со старой страницей
  it("«Отправить» нажата, страница перезагрузилась: число откликов уходит со следующей страницы", async () => {
    const before = context({ url: RESPONSE("1"), queue: [item("1")], config: { submitMode: "auto" } });
    Object.assign(before.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });
    before.ctx.archive.check.mockResolvedValue({ state: "open", responses: 703 });
    const storage = new MemoryStorage();
    // Страница ушла во время конвейера: сохранено только то, что записал onSubmit
    before.ctx.pipeline.applyOnPage.mockImplementation(async () => {
      before.ctx.state.queueSubmitted = "1";
      await new StateRepository(storage).save(before.ctx.state);
      return "stopped";
    });
    await run(new QueueStep(before.ctx).resume());

    document.body.innerHTML = `<main><div data-qa="already-responded-text">Вы откликнулись</div></main>`;
    const after = context({ url: "https://hh.ru/vacancy/1", queue: [], config: { submitMode: "auto" } });
    after.ctx.state = await new StateRepository(storage).load();
    await run(new QueueStep(after.ctx).resume());

    expect(after.ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null, responses: 703 }, ".NET");
  });

  it("капча посреди вакансии: очередь на паузе, статус не уходит (#52)", async () => {
    const { ctx, visited, messages } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "captcha", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
    expect(messages.at(-1)).toContain("Капча посреди отклика");
  });

  describe("капча после «Отправить» (#78)", () => {
    const submitted = (url: string) => {
      const env = context({ url, queue: [item("1"), item("2")], config: { submitMode: "auto" } });
      Object.assign(env.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true, queueSubmitted: "1" });
      return env;
    };

    const expectStopped = ({ ctx, visited, messages }: ReturnType<typeof submitted>) => {
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
      expect(ctx.persist).toHaveBeenCalled();
      expect(messages.at(-1)).toContain("мог уйти");
      expect(messages.at(-1)).not.toContain("не нажата");
    };

    it("конвейер вернул капчу: статус не уходит, неудачей не считается, сообщение — проверить отклик", async () => {
      const env = submitted(RESPONSE("1"));
      env.ctx.state.queueFailStreak = 2;
      env.ctx.state.queueSubmitted = null;
      // Отметку ставит onSubmit уже внутри конвейера
      env.ctx.pipeline.applyOnPage.mockImplementation(async () => {
        env.ctx.state.queueSubmitted = "1";
        return "captcha";
      });

      await run(new QueueStep(env.ctx).resume());

      expectStopped(env);
      expect(env.ctx.state.queueFailStreak).toBe(2);
    });

    it("новая страница после клика — капча: очередь останавливается сразу, а не ждёт решения", async () => {
      document.body.innerHTML = "<main></main>";
      const env = submitted("https://hh.ru/account/captcha");
      env.ctx.captcha.consumeHit.mockReturnValue(true);

      await run(new QueueStep(env.ctx).resume());

      expectStopped(env);
      expect(env.ctx.captcha.waitUntilClear).not.toHaveBeenCalled();
      expect(env.ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
    });

    it("капча дорисовалась, пока ждём подтверждение на новой странице", async () => {
      document.body.innerHTML = "<main>Вакансия</main>";
      const env = submitted("https://hh.ru/vacancy/1");
      let shown = false;
      env.ctx.captcha.consumeHit.mockImplementation(() => shown);
      setTimeout(() => (shown = true), 1000);

      await run(new QueueStep(env.ctx).resume());

      expectStopped(env);
    });
  });

  describe("капча перед следующей вакансией (#78)", () => {
    it.each<[ApplyResult, number]>([
      ["success", 1],
      ["dry_run", 0],
    ])("после исхода %s: страница не меняется, очередь остановлена", async (result, reports) => {
      const { ctx, visited, messages } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], config: { submitMode: result === "dry_run" ? "dry" : "auto" } });
      Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });
      let shown = false;
      ctx.captcha.consumeHit.mockImplementation(() => shown);
      ctx.pipeline.applyOnPage.mockImplementation(async () => {
        shown = true;
        return result;
      });

      await run(new QueueStep(ctx).resume());

      expect(visited).toEqual([]);
      expect(ctx.backend.reportStatus).toHaveBeenCalledTimes(reports);
      expect(ctx.state.queueRunning).toBe(false);
      expect(ctx.persist).toHaveBeenCalled();
      expect(messages.at(-1)).toContain("Капча");
    });

    it("в паузе перед переходом: страница не меняется, статусов нет", async () => {
      const { ctx, visited, messages } = context({ queue: [item("1")], config: { submitMode: "auto" } });
      let shown = false;
      ctx.captcha.consumeHit.mockImplementation(() => shown);
      // setStep — сразу перед паузой
      ctx.panel.setStep.mockImplementation(() => {
        shown = true;
      });

      await run(new QueueStep(ctx).toggle());

      expect(visited).toEqual([]);
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(ctx.state.queueRunning).toBe(false);
      expect(messages.at(-1)).toContain("Капча");
    });

    it("запуск при капче на странице — не уходит", async () => {
      const { ctx, visited } = context({ queue: [item("1")] });
      ctx.captcha.consumeHit.mockReturnValue(true);

      await run(new QueueStep(ctx).toggle());

      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
    });

    it("капча решена до запуска: старая отметка не останавливает очередь", async () => {
      const { ctx, visited } = context({ queue: [item("1")] });
      ctx.captcha.consumeHit.mockReturnValueOnce(true);

      await run(new QueueStep(ctx).toggle());

      expect(visited).toEqual([RESPONSE("1")]);
      expect(ctx.state.queueRunning).toBe(true);
    });
  });

  it("исключение внутри шага — очередь на паузу с сообщением, а не зависшая (#52)", async () => {
    const { ctx, messages } = context();
    ctx.backend.getQueue.mockRejectedValue(new Error("сбой"));

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.panel.setQueueActive).toHaveBeenLastCalledWith(false);
    expect(messages.at(-1)).toContain("Ошибка очереди: сбой");
  });

  it("конвейер остановлен посреди вакансии: статус не уходит, очередь не трогается (#49)", async () => {
    const { ctx, visited } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "stopped", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
    expect(ctx.state.queueCurrent?.id).toBe("1");
  });

  it("пробный режим: на сервер ничего не уходит, очередь идёт дальше", async () => {
    const { ctx, visited } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "dry_run" });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([RESPONSE("2")]);
  });

  it("анкета без ответов: вопросы на сервер, статус не отправляется, очередь идёт дальше", async () => {
    renderResponsePage({ questionnaire: true });
    const { ctx, visited } = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "outline", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.submitQuestionnaire).toHaveBeenCalledWith("1", expect.arrayContaining([expect.objectContaining({ type: "Radio" })]));
    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([RESPONSE("2")]);
  });

  it("анкета не распозналась — Skipped, как раньше", async () => {
    document.body.innerHTML = "";
    const { ctx } = context({ url: RESPONSE("1"), queue: [item("1")], result: "outline", config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });

    await run(new QueueStep(ctx).resume());

    expect(ctx.backend.submitQuestionnaire).not.toHaveBeenCalled();
    expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", expect.objectContaining({ status: "Skipped" }), ".NET");
  });

  it("страница от hh.ru после прошлого отклика пришла раньше перехода — открыть форму, а не Failed", async () => {
    const { ctx, visited } = context({ url: "https://hh.ru/vacancy/999?from=response", queue: [item("1")], config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: false });

    await run(new QueueStep(ctx).resume());

    expect(visited).toEqual([RESPONSE("1")]);
    expect(ctx.state.queueOpened).toBe(true);
    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
  });

  // #75: без входа hh.ru ведёт сюда (проверено 2026-11-09)
  const SIGNUP = "https://hh.ru/account/signup?postponed=&backurl=%2Fsearch%2Fvacancy&hhtmFrom=vacancy_response";

  it.each([SIGNUP, "https://hh.ru/account/login?backurl=%2F"])(
    "слетел вход (%s): очередь остановлена с причиной «нет входа», событие SignedOut, статус не меняется (#75, #95)",
    async (url) => {
      const { ctx, visited, messages } = context({ url, queue: [item("1"), item("2")], config: { submitMode: "auto" } });
      Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });

      await run(new QueueStep(ctx).resume());

      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(ctx.backend.reportEvent).toHaveBeenCalledWith("SignedOut", expect.any(String));
      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
      expect(messages.at(-1)).toContain("Нет входа в hh.ru");
      expect(messages.at(-1)).not.toContain("backurl");
    },
  );

  it.each([
    ["другую вакансию", "https://hh.ru/vacancy/999", "/vacancy/999"],
  ])("hh.ru увёл с формы на %s: очередь остановлена, статус не меняется (#75)", async (_name, url, path) => {
    const { ctx, visited, messages } = context({ url, queue: [item("1"), item("2")], config: { submitMode: "auto" } });
    Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });

    await run(new QueueStep(ctx).resume());

    expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.panel.setQueueActive).toHaveBeenLastCalledWith(false);
    expect(messages.at(-1)).toContain(path);
    expect(messages.at(-1)).not.toContain("backurl");
    expect(ctx.persist).toHaveBeenCalled();
  });

  // Прогон по адресам очереди: после каждого resume подменный nav уже стоит на следующей форме
  const queueRun = (results: ApplyResult[], config: Partial<AppConfig> = { submitMode: "auto" }) => {
    const queue = ["1", "2", "3", "4", "5", "6"].map(item);
    const env = context({ url: RESPONSE("1"), queue, config });
    Object.assign(env.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });
    for (const result of results) env.ctx.pipeline.applyOnPage.mockResolvedValueOnce(result);
    return { ...env, step: new QueueStep(env.ctx) };
  };

  it("три неудачи подряд — очередь останавливается, четвёртая вакансия не открывается (#75)", async () => {
    const { ctx, step, visited, messages } = queueRun(["skipped", "failed", "unclear"]);

    for (let i = 0; i < 3; i++) await run(step.resume());

    expect(ctx.backend.reportStatus).toHaveBeenCalledTimes(3);
    expect(visited).toEqual([RESPONSE("2"), RESPONSE("3")]);
    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.state.queueCurrent).toBeNull();
    expect(messages.at(-1)).toContain("3 неудачи подряд");
  });

  it("удача сбрасывает счётчик неудач (#75)", async () => {
    const { ctx, step, visited } = queueRun(["skipped", "failed", "success", "skipped", "failed"]);

    for (let i = 0; i < 5; i++) await run(step.resume());

    expect(ctx.state.queueRunning).toBe(true);
    expect(visited.at(-1)).toBe(RESPONSE("6"));
  });

  it("пробный режим: три неудачи подряд тоже останавливают, статусы не уходят (#75)", async () => {
    const { ctx, step, visited } = queueRun(["skipped", "skipped", "skipped"], { submitMode: "dry" });

    for (let i = 0; i < 3; i++) await run(step.resume());

    expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(visited).toEqual([RESPONSE("2"), RESPONSE("3")]);
    expect(ctx.state.queueRunning).toBe(false);
  });

  it("новый запуск очереди начинает счёт неудач заново (#75)", async () => {
    const { ctx } = context({ queue: [item("1")] });
    ctx.state.queueFailStreak = 2;

    await run(new QueueStep(ctx).toggle());

    expect(ctx.state.queueFailStreak).toBe(0);
  });

  it("счётчик неудач переживает переход между страницами (#75)", async () => {
    const repository = new StateRepository(new MemoryStorage());
    const state = new AppState();
    state.queueFailStreak = 2;

    await repository.save(state);

    expect((await repository.load()).queueFailStreak).toBe(2);
  });

  it("статус не дошёл до сервера или кнопка неактивна — остановка без перехода", async () => {
    const lost = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], config: { submitMode: "auto" } });
    Object.assign(lost.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });
    lost.ctx.backend.reportStatus.mockResolvedValue({ ok: false, error: "сервер ответил 500" } as never);
    await run(new QueueStep(lost.ctx).resume());
    expect(lost.ctx.state.queueRunning).toBe(false);
    expect(lost.visited).toEqual([]);

    const disabled = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "disabled" });
    Object.assign(disabled.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });
    await run(new QueueStep(disabled.ctx).resume());
    expect(disabled.ctx.state.queueRunning).toBe(false);
    expect(disabled.ctx.backend.reportStatus).not.toHaveBeenCalled();
  });

  it("дневной лимит hh.ru: очередь стоит, статус не меняется, свой счётчик исчерпан, событие DailyLimit (#96)", async () => {
    document.body.innerHTML = `<main><div data-qa="negotiations-limit-exceeded-error">Ошибка</div></main>`;
    const env = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "limit", config: { submitMode: "auto" } });
    Object.assign(env.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });
    await run(new QueueStep(env.ctx).resume());
    expect(env.ctx.state.queueRunning).toBe(false);
    expect(env.ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(env.visited).toEqual([]);
    expect(await env.ctx.limit.isReached()).toBe(true);
    expect(env.ctx.backend.reportEvent).toHaveBeenCalledWith("DailyLimit", expect.stringContaining("hh.ru"));
  });

  // #168: одна формулировка без кода ошибки — очередь стоит, но счётчик до полуночи не исчерпывается
  it("текст о лимите без кода ошибки: очередь стоит, свой счётчик не исчерпан", async () => {
    document.body.innerHTML = `<main><div role="alert">Вы исчерпали лимит откликов, попробуйте отправить отклик позднее</div></main>`;
    const env = context({ url: RESPONSE("1"), queue: [item("1"), item("2")], result: "limit", config: { submitMode: "auto" } });
    Object.assign(env.ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"] });
    await run(new QueueStep(env.ctx).resume());
    expect(env.ctx.state.queueRunning).toBe(false);
    expect(env.ctx.backend.reportStatus).not.toHaveBeenCalled();
    expect(await env.ctx.limit.isReached()).toBe(false);
  });

  describe("отклик без формы: hh.ru отправляет резюме при открытии страницы (#201)", () => {
    const quickRun = (config: Partial<AppConfig> = { submitMode: "auto" }, queue = [item("1"), item("2")]) => {
      const env = context({ queue, config });
      env.ctx.probe.check.mockImplementation(async (id) => ({ state: id === "1" ? "quick" : "form" }));
      return { ...env, step: new QueueStep(env.ctx) };
    };

    it("пробный режим: страница не открывается, статус и лимит не меняются, очередь идёт дальше", async () => {
      const { ctx, step, visited, messages } = quickRun({ submitMode: "dry" });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(await ctx.limit.count()).toBe(0);
      expect(messages.join("\n")).toContain("отправил бы резюме сразу");
    });

    it("пробный режим: узнать не удалось — ни одна страница не открывается, после трёх подряд очередь стоит", async () => {
      const { ctx, step, visited } = quickRun({ submitMode: "dry" }, ["1", "2", "3", "4"].map(item));
      ctx.probe.check.mockResolvedValue({ state: "unknown", error: "ответ 503" });

      await run(step.toggle());

      expect(visited).toEqual([]);
      expect(ctx.probe.check).toHaveBeenCalledTimes(3);
      expect(ctx.state.queueRunning).toBe(false);
    });

    it("«нажимаю сам»: такая страница не открывается, вакансия остаётся в очереди (#207)", async () => {
      const { ctx, step, visited } = quickRun({ submitMode: "manual" });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(await ctx.limit.count()).toBe(0);
    });

    it("«нажимаю сам»: узнать не удалось — не открывается и неудачей на сервер не уходит (#207)", async () => {
      const { ctx, step, visited } = quickRun({ submitMode: "manual" }, ["1", "2", "3", "4"].map(item));
      ctx.probe.check.mockResolvedValue({ state: "unknown", error: "ответ 503" });

      await run(step.toggle());

      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
    });

    it("режим сменили с «авто» на «нажимаю сам» во время проверки — страница не открывается (#207)", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.archive.check.mockImplementationOnce(async () => {
        ctx.config.submitMode = "manual";
        return { state: "open" };
      });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
    });

    it("пробный режим: капча — страница не открывается, очередь стоит", async () => {
      const { ctx, step, visited, messages } = quickRun({ submitMode: "dry" });
      ctx.probe.check.mockResolvedValue({ state: "captcha" });

      await run(step.toggle());

      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
      expect(messages.at(-1)).toContain("капчу");
    });

    it("пробный режим включили во время проверки — страница не открывается", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.archive.check.mockImplementationOnce(async () => {
        ctx.config.submitMode = "dry";
        return { state: "open" };
      });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
      expect(await ctx.limit.count()).toBe(0);
    });

    it("нет входа — очередь стоит, владельцу сообщается", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.probe.check.mockResolvedValue({ state: "signin" });

      await run(step.toggle());

      expect(visited).toEqual([]);
      expect(ctx.state.queueRunning).toBe(false);
      expect(ctx.backend.reportEvent).toHaveBeenCalledWith("SignedOut", expect.any(String));
    });

    it("боевой режим: отклик учтён до открытия, затем Applied и письмо вдогонку", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.archive.check.mockResolvedValue({ state: "open", responses: 12 });
      ctx.nav.go.mockImplementationOnce((to) => {
        expect(ctx.state.queueSubmitted).toBe("1");
        visited.push(to);
      });

      await run(step.toggle());
      expect(visited).toEqual([RESPONSE("1")]);
      expect(await ctx.limit.count()).toBe(1);
      expect(ctx.state.queueRunApplied).toBe(1);

      renderDelivered();
      await run(step.resume());

      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.pipeline.addLateLetter).toHaveBeenCalledTimes(1);
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null, responses: 12 }, ".NET");
      expect(await ctx.limit.count()).toBe(1);
      document.body.innerHTML = "";
    });

    it("боевой режим: вакансия в архиве — страница не открывается", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.archive.check.mockResolvedValue({ state: "archived" });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: "вакансия в архиве" }, ".NET");
    });

    it("на сервере несколько резюме: какое уйдёт, неизвестно — не открывается, Skipped с причиной", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.backend.getResumes.mockResolvedValue({ ok: true, resumes: [{ name: ".NET", match: "C# .NET" }, { name: "Go", match: "Go" }] });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("2")]);
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: expect.stringContaining("вручную") }, ".NET");
      expect(await ctx.limit.count()).toBe(0);
    });

    it("боевой режим: узнать не удалось — открывается как раньше", async () => {
      const { ctx, step, visited } = quickRun();
      ctx.probe.check.mockResolvedValue({ state: "unknown", error: "нет ответа" });

      await run(step.toggle());

      expect(visited).toEqual([RESPONSE("1")]);
      expect(ctx.state.queueSubmitted).toBeNull();
    });
  });

  describe("вакансия в архиве (#70)", () => {
    const archived = (config: Partial<AppConfig> = { submitMode: "auto" }) => {
      const env = queueRun([], config);
      env.ctx.archive.check.mockResolvedValue({ state: "archived" });
      return env;
    };

    it("Skipped с причиной, «Отправить» не нажимается, очередь идёт дальше, неудачей не считается", async () => {
      const { ctx, step, visited, messages } = archived();
      ctx.state.queueFailStreak = 2;

      await run(step.resume());

      expect(ctx.archive.check).toHaveBeenCalledWith("1");
      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: "вакансия в архиве" }, ".NET");
      expect(ctx.state.queueFailStreak).toBe(0);
      expect(ctx.state.queueRunning).toBe(true);
      expect(visited).toEqual([RESPONSE("2")]);
      expect(messages.some((m) => m.includes("в архиве"))).toBe(true);
    });

    it("архивные подряд очередь не останавливают", async () => {
      const { ctx, step, visited } = archived();

      for (let i = 0; i < 4; i++) await run(step.resume());

      expect(ctx.state.queueRunning).toBe(true);
      expect(ctx.backend.reportStatus).toHaveBeenCalledTimes(4);
      expect(visited.at(-1)).toBe(RESPONSE("5"));
    });

    it("пробный режим: статус не уходит, только журнал, очередь идёт дальше", async () => {
      const { ctx, step, visited, messages } = archived({ submitMode: "dry" });

      await run(step.resume());

      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(visited).toEqual([RESPONSE("2")]);
      expect(messages.some((m) => m.includes("в архиве") && m.includes("пробный режим"))).toBe(true);
    });

    it("вакансию закрыл hh.ru — Skipped «вакансия недоступна», «Отправить» не нажимается (#99)", async () => {
      const { ctx, step, visited, messages } = queueRun([], { submitMode: "auto" });
      ctx.archive.check.mockResolvedValue({ state: "unavailable" });
      ctx.state.queueFailStreak = 2;

      await run(step.resume());

      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: "вакансия недоступна" }, ".NET");
      expect(ctx.state.queueFailStreak).toBe(0);
      expect(ctx.state.queueRunning).toBe(true);
      expect(visited).toEqual([RESPONSE("2")]);
      expect(messages.some((m) => m.includes("недоступна на hh.ru"))).toBe(true);
    });

    it("отклик на сайте работодателя — Skipped с причиной, а не ошибка (#94)", async () => {
      const { ctx, step, visited } = queueRun([], { submitMode: "auto" });
      ctx.archive.check.mockResolvedValue({ state: "external" });

      await run(step.resume());

      expect(ctx.pipeline.applyOnPage).not.toHaveBeenCalled();
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: "отклик только на сайте работодателя" }, ".NET");
      expect(visited).toEqual([RESPONSE("2")]);
    });

    it("вместо формы открылась страница работодателя — Skipped, очередь идёт дальше (#94)", async () => {
      const { ctx, visited } = context({ url: "https://hh.ru/vrsurvey/courier_magnit", queue: [item("1"), item("2")], config: { submitMode: "auto" } });
      Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });

      await run(new QueueStep(ctx).resume());

      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Skipped", reason: "отклик только на сайте работодателя" }, ".NET");
      expect(ctx.state.queueRunning).toBe(true);
      expect(visited).toEqual([RESPONSE("2")]);
    });

    it("проверка не удалась — отклик как обычно, причина в журнале", async () => {
      const { ctx, step, messages } = queueRun(["success"]);
      ctx.archive.check.mockResolvedValue({ state: "unknown", error: "ответ 500" });

      await run(step.resume());

      expect(ctx.pipeline.applyOnPage).toHaveBeenCalledTimes(1);
      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null }, ".NET");
      expect(messages.some((m) => m.includes("Проверка архива") && m.includes("ответ 500"))).toBe(true);
    });

    it("открытая вакансия — конвейер как раньше", async () => {
      const { ctx, step } = queueRun(["success"]);

      await run(step.resume());

      expect(ctx.archive.check).toHaveBeenCalledTimes(1);
      expect(ctx.pipeline.applyOnPage).toHaveBeenCalledTimes(1);
    });

    // #148: число откликов с той же страницы — в отчёт об отправке, только у Applied
    it("число откликов со страницы уходит в отчёт Applied и в журнал", async () => {
      const { ctx, step, messages } = queueRun(["success"]);
      ctx.archive.check.mockResolvedValue({ state: "open", responses: 176 });

      await run(step.resume());

      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", { status: "Applied", reason: null, responses: 176 }, ".NET");
      expect(messages.some((m) => m.includes("откликов на hh.ru — 176"))).toBe(true);
    });

    it("неудачный отклик — без числа откликов", async () => {
      const { ctx, step } = queueRun(["failed"]);
      ctx.archive.check.mockResolvedValue({ state: "open", responses: 176 });

      await run(step.resume());

      expect(ctx.backend.reportStatus).toHaveBeenCalledWith("1", toStatusReport("failed"), ".NET");
    });

    it("очередь остановили, пока шла проверка, — статус не уходит, дальше не идёт", async () => {
      const { ctx, step, visited } = archived();
      ctx.archive.check.mockImplementation(async () => {
        ctx.state.queueRunning = false;
        return { state: "archived" };
      });

      await run(step.resume());

      expect(ctx.backend.reportStatus).not.toHaveBeenCalled();
      expect(visited).toEqual([]);
    });

    it("чужая страница вместо формы — проверки нет, очередь остановлена как раньше (#75)", async () => {
      const { ctx } = context({ url: "https://hh.ru/account/signup", queue: [item("1")], config: { submitMode: "auto" } });
      Object.assign(ctx.state, { queueRunning: true, queueCurrent: item("1"), queueTried: ["1"], queueOpened: true });

      await run(new QueueStep(ctx).resume());

      expect(ctx.archive.check).not.toHaveBeenCalled();
      expect(ctx.state.queueRunning).toBe(false);
    });
  });

  it("дневной лимит исчерпан — очередь не открывает вакансии", async () => {
    const { ctx, visited } = context({ queue: [item("1")], dailyLimit: 0 });
    await run(new QueueStep(ctx).toggle());
    expect(visited).toEqual([]);
    expect(ctx.state.queueRunning).toBe(false);
    expect(ctx.backend.reportEvent).toHaveBeenCalledWith("DailyLimit", expect.stringContaining("0"));
  });
});

describe("SearchStep.send — выдача на сервер (#27)", () => {
  const SEARCH = "https://hh.ru/search/vacancy?text=C%23";
  const card = (id: string, title: string, responded = false) => `
    <div data-qa="vacancy-serp__vacancy">
      <a data-qa="serp-item__title" href="https://tver.hh.ru/vacancy/${id}?query=C%23">${title}</a>
      <div data-qa="vacancy-serp__vacancy-employer">Acme</div>
      <div data-qa="vacancy-serp__vacancy_snippet_requirement">Опыт с ASP.NET Core и PostgreSQL</div>
      ${responded ? "<span data-qa=\"vacancy-serp__vacancy_responded\"></span>" : ""}
    </div>`;

  beforeEach(() => {
    document.body.innerHTML = card("1", "C# разработчик") + card("2", "Backend .NET") + card("3", "Уже откликались", true);
  });

  it("карточки без отклика уходят в поиск на сервере, итог — в журнал", async () => {
    const { ctx, messages } = context({ url: SEARCH, config: { importSearch: "dotnet" } });

    expect(await new SearchStep(ctx).send()).toBe(true);

    const [search, cards] = ctx.backend.importVacancies.mock.calls[0];
    expect(search).toBe("dotnet");
    expect(cards.map((c) => c.id)).toEqual(["1", "2"]);
    expect(cards[0]).toMatchObject({ title: "C# разработчик", company: "Acme", url: "https://hh.ru/vacancy/1" });
    expect(cards[0].description).toContain("ASP.NET Core");
    expect(messages.at(-1)).toContain("получено 2, новых 2");
  });

  it("без поиска на сервере и не на выдаче — ничего не отправляет", async () => {
    const noSearch = context({ url: SEARCH });
    expect(await new SearchStep(noSearch.ctx).send()).toBe(false);
    expect(noSearch.messages.at(-1)).toContain("поиск");

    const notSearch = context({ url: "https://hh.ru/vacancy/1", config: { importSearch: "dotnet" } });
    expect(await new SearchStep(notSearch.ctx).send()).toBe(false);
    expect(notSearch.ctx.backend.importVacancies).not.toHaveBeenCalled();
    expect(noSearch.ctx.backend.importVacancies).not.toHaveBeenCalled();
  });

  it("ошибка сервера (нет такого поиска) — в журнал", async () => {
    const { ctx, messages } = context({ url: SEARCH, config: { importSearch: "нет такого" } });
    ctx.backend.importVacancies.mockResolvedValue({ ok: false, error: "сервер ответил 400: поиск «нет такого» не найден" } as never);

    expect(await new SearchStep(ctx).send()).toBe(false);
    expect(messages.at(-1)).toContain("не найден");
  });
});

describe("DialogStep", () => {
  const CHATS = "https://tver.hh.ru/chat";
  const reply = (chatId: number): AutoReply => ({ chatId, vacancyId: String(chatId), title: `C# ${chatId}`, company: "Acme" });
  const chat = (chatId: number): DialogChat => ({
    chatId, vacancyId: String(chatId), title: "C#", company: "Acme", state: "DISCARD", messageId: chatId * 10, text: "К сожалению…", at: "2026-10-26T10:00:00+03:00", fromEmployer: true,
  });
  const reader = (writable: number[]) => ({
    recent: vi.fn(async () => [chat(1), chat(2)]),
    history: vi.fn(async (_id: number): Promise<ChatHistoryMessage[]> => []),
    writePossibility: vi.fn(async (id: number) => (writable.includes(id) ? { canWrite: true, reason: null } : { canWrite: false, reason: "WITHOUT_INVITATION" })),
  });

  it("переписка (#187): только где последним написал работодатель и не отказ; сбой не мешает синхронизации", async () => {
    const { ctx, messages } = context({ url: CHATS });
    const past = [{ messageId: 1, text: "Готов выйти через две недели", at: "2026-10-25T10:00:00+03:00", fromEmployer: false }];
    const question = (id: number): DialogChat => ({ ...chat(id), state: "RESPONSE" });
    const chats = {
      ...reader([]),
      recent: vi.fn(async () => [chat(1), { ...question(2), fromEmployer: false }, question(3), question(4), question(5)]),
      history: vi.fn(async (id: number) => {
        if (id === 4) throw new Error("hh.ru ответил 500");
        return past;
      }),
    };

    await run(new DialogStep(ctx, chats, vi.fn()).run());

    expect(chats.history.mock.calls.map(([id]) => id)).toEqual([3, 4]);
    const sent = ctx.backend.importDialogs.mock.calls[0][0];
    expect(sent.map((c) => c.history)).toEqual([undefined, undefined, past, undefined, undefined]);
    expect(messages.some((m) => m.includes("Переписка") && m.includes("500"))).toBe(true);
  });

  it("чаты — на сервер; закрытая переписка — автоответ невозможен; пробный режим ничего не отправляет", async () => {
    const { ctx, visited, messages } = context({ url: CHATS, autoReplies: [reply(1), reply(2)] });
    const chats = reader([2]);

    await run(new DialogStep(ctx, chats, vi.fn()).run());

    expect(ctx.backend.importDialogs.mock.calls[0][0].map((c) => c.chatId)).toEqual([1, 2]);
    expect(ctx.backend.reportAutoReply).toHaveBeenCalledTimes(1);
    expect(ctx.backend.reportAutoReply).toHaveBeenCalledWith(1, false, expect.stringContaining("после приглашения"));
    expect(messages.some((m) => m.includes("Пробный режим") && m.includes("C# 2"))).toBe(true);
    expect(ctx.state.autoReplies).toEqual([]);
    expect(visited).toEqual([]);
  });

  it("«спасибо» выключено в настройках (#123): чаты уходят на сервер, работодателю ничего не пишется", async () => {
    const { ctx, visited, messages } = context({ url: CHATS, autoReplies: [reply(1), reply(2)], config: { submitMode: "auto", thanksOnReject: false } });
    const chats = reader([1, 2]);
    const send = vi.fn();

    await run(new DialogStep(ctx, chats, send).run());

    expect(ctx.backend.importDialogs).toHaveBeenCalledTimes(1);
    expect(chats.writePossibility).not.toHaveBeenCalled();
    expect(ctx.backend.reportAutoReply).not.toHaveBeenCalled();
    expect(send).not.toHaveBeenCalled();
    expect(visited).toEqual([]);
    expect(messages.some((m) => m.includes("«Спасибо» на отказы выключено"))).toBe(true);
  });

  it("не на странице чатов — ничего не собирает", async () => {
    const { ctx } = context({ url: "https://hh.ru/vacancy/1" });
    const chats = reader([]);

    await run(new DialogStep(ctx, chats, vi.fn()).run());

    expect(chats.recent).not.toHaveBeenCalled();
    expect(ctx.backend.importDialogs).not.toHaveBeenCalled();
  });

  it("без пробного режима: открывает чат, отправляет шаблон, переходит к следующему", async () => {
    const { ctx, visited, setUrl } = context({ url: CHATS, autoReplies: [reply(1), reply(2)], config: { submitMode: "auto", rejectionReply: "Спасибо!" } });
    const send = vi.fn(async () => ({ ok: true as const }));
    const step = new DialogStep(ctx, reader([1, 2]), send);

    await run(step.run());
    expect(visited).toEqual(["https://tver.hh.ru/chat/1"]);
    expect(step.accepts("chat", ctx.state)).toBe(true);

    await run(step.resume());
    expect(send).toHaveBeenCalledWith("Спасибо!");
    expect(ctx.backend.reportAutoReply).toHaveBeenCalledWith(1, true, undefined);
    expect(visited.at(-1)).toBe("https://tver.hh.ru/chat/2");

    // hh.ru открыл не тот чат — в чужой не пишем
    setUrl("https://tver.hh.ru/chat/999");
    await run(step.resume());
    expect(send).toHaveBeenCalledTimes(1);
    expect(ctx.backend.reportAutoReply).toHaveBeenLastCalledWith(2, false, "чат не открылся");
    expect(ctx.state.autoReplies).toEqual([]);
    expect(step.accepts("chat", ctx.state)).toBe(false);
  });

  it("чат с id, начинающимся так же, — чужой: не пишем", async () => {
    const { ctx } = context({ url: "https://tver.hh.ru/chat/123", config: { submitMode: "auto" } });
    ctx.state.autoReplies = [reply(12)];
    const send = vi.fn(async () => ({ ok: true as const }));

    await run(new DialogStep(ctx, reader([12]), send).resume());

    expect(send).not.toHaveBeenCalled();
    expect(ctx.backend.reportAutoReply).toHaveBeenCalledWith(12, false, "чат не открылся");
  });

  it("повторяет только отчёт, если сервер был недоступен после отправки", async () => {
    const candidate = { ...reply(1), messageId: 101 };
    const { ctx, setUrl, visited } = context({ url: `${CHATS}/1`, autoReplies: [candidate], config: { submitMode: "auto" } });
    ctx.state.autoReplies = [candidate];
    ctx.backend.reportAutoReply.mockResolvedValueOnce({ ok: false, error: "сервер недоступен" });
    const send = vi.fn(async () => ({ ok: true as const }));

    await run(new DialogStep(ctx, reader([1]), send).resume());
    setUrl(CHATS);
    await run(new DialogStep(ctx, reader([1]), send).run());

    expect(send).toHaveBeenCalledTimes(1);
    expect(ctx.backend.reportAutoReply.mock.calls).toEqual([[1, true, undefined, 101], [1, true, undefined, 101]]);
    expect(visited).toEqual([]);
  });

  it("после потери страницы в момент отправки не нажимает повторно", async () => {
    const { ctx } = context({ url: `${CHATS}/1`, config: { submitMode: "auto" } });
    ctx.state.autoReplies = [{ ...reply(1), messageId: 101 }];
    const send = vi.fn(async () => ({ ok: true as const })).mockRejectedValueOnce(new Error("страница сменилась"));

    await expect(new DialogStep(ctx, reader([1]), send).resume()).rejects.toThrow("страница сменилась");
    await run(new DialogStep(ctx, reader([1]), send).resume());

    expect(send).toHaveBeenCalledTimes(1);
    expect(ctx.backend.reportAutoReply).toHaveBeenCalledWith(1, false, expect.stringContaining("результат отправки неизвестен"), 101);
  });

  it("пробный режим включили во время автоответов — остановиться, не отправляя", async () => {
    const { ctx } = context({ url: "https://tver.hh.ru/chat/1" });
    ctx.state.autoReplies = [reply(1)];
    const send = vi.fn();

    await run(new DialogStep(ctx, reader([1]), send).resume());

    expect(send).not.toHaveBeenCalled();
    expect(ctx.backend.reportAutoReply).not.toHaveBeenCalled();
    expect(ctx.state.autoReplies).toEqual([]);
  });
});

describe("DialogStep: ошибки", () => {
  it("сервер не принял чаты — в панели ошибка, а не «Собираю чаты…»", async () => {
    const { ctx } = context({ url: "https://tver.hh.ru/chat" });
    ctx.backend.importDialogs.mockResolvedValue({ ok: false, error: "сервер ответил 500" } as never);
    const chats = { recent: vi.fn(async () => []), writePossibility: vi.fn(), history: vi.fn() };

    await run(new DialogStep(ctx, chats, vi.fn()).run());

    expect(ctx.panel.setStep).toHaveBeenLastCalledWith("Синхронизация чатов: ошибка — см. журнал");
  });
});

describe("снимок страницы при сбое (#206)", () => {
  const started = async (result: ApplyResult, url = RESPONSE("1"), config: Partial<AppConfig> = { submitMode: "auto" }) => {
    const c = context({ url, result, queue: [], config });
    c.ctx.state.queueRunning = true;
    c.ctx.state.queueOpened = true;
    c.ctx.state.queueCurrent = item("1");
    await run(new QueueStep(c.ctx).resume());
    return c;
  };

  it.each<[ApplyResult, number]>([
    ["skipped", 1], ["failed", 1], ["unclear", 1], ["disabled", 1], ["success", 0], ["captcha", 0], ["stopped", 0], ["dry_run", 0],
  ])("исход %s → снимков %i", async (result, count) => {
    const { ctx } = await started(result);
    expect(ctx.failures.save).toHaveBeenCalledTimes(count);
  });

  it("снимок делается до сообщения серверу и перехода дальше, с тем, что вырезать из журнала", async () => {
    const { ctx } = await started("skipped");
    expect(ctx.failures.save).toHaveBeenCalledWith({ kind: "response", subject: "1", reason: "форма отклика не открылась", personal: ["Вакансия 1", "Acme", ".NET", undefined] });
    expect(ctx.failures.save.mock.invocationCallOrder[0]).toBeLessThan(ctx.backend.reportStatus.mock.invocationCallOrder[0]);
  });

  it("неузнанная страница снимается, страница входа — нет", async () => {
    expect((await started("success", "https://hh.ru/blocked")).ctx.failures.save).toHaveBeenCalledTimes(1);
    expect((await started("success", "https://hh.ru/account/login")).ctx.failures.save).not.toHaveBeenCalled();
  });

  it("чат: не ушло «спасибо» — снимок, закрытая переписка — нет", async () => {
    for (const [warning, count] of [["", 1], ['<div data-qa="chatik-chat-warning">Переписка недоступна</div>', 0]] as const) {
      document.body.innerHTML = warning;
      const { ctx } = context({ url: "https://hh.ru/chat/5", config: { submitMode: "auto", thanksOnReject: true } });
      ctx.state.autoReplies = [{ chatId: 5, title: "C#" } as AutoReply];
      await run(new DialogStep(ctx, undefined, async () => ({ ok: false, error: "поле сообщения не найдено" })).resume());
      expect(ctx.failures.save).toHaveBeenCalledTimes(count);
    }
    document.body.innerHTML = "";
  });
});
