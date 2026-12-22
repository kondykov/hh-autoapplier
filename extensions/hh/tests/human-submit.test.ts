import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ApplyPipeline } from "../src/apply/pipeline";
import { DEFAULT_CONFIG } from "../src/core/config";
import { DailyLimit } from "../src/core/daily-limit";
import { AppState } from "../src/core/state";
import { Logger } from "../src/infra/logger";
import { MemoryStorage } from "../src/infra/storage";
import { StaticTemplateProvider } from "../src/letters/letter-provider";
import { QueueStep } from "../src/pages/queue-step";
import { markSubmitted, type StepContext } from "../src/pages/step-context";
import { isDryRun, isQueueOn, type QueueItem } from "../src/queue/queue-mode";
import { ResumeSelector } from "../src/resume/selector";
import { letterValue, renderResponsePage, resetSubmits, resumeTitle, showCaptcha, submits, type FormOptions } from "./fixtures/response-form";

// Режим «нажимаю сам» (#207): настоящие очередь и конвейер на разметке формы hh.ru, подменены сервер и навигация
const FORM = (id: string) => `https://hh.ru/applicant/vacancy_response?vacancyId=${id}`;
const setUrl = (url: string) => (window as unknown as { happyDOM: { setURL(url: string): void } }).happyDOM.setURL(url);
const item = (id: string): QueueItem => ({ id, title: `Вакансия ${id}`, company: "Acme", resume: ".NET", resumeMatch: "C# .NET" });

// Нажатие человека: у программного click() isTrusted === false
function press(selector = "#submit") {
  const event = new MouseEvent("click", { bubbles: true, cancelable: true });
  Object.defineProperty(event, "isTrusted", { value: true });
  document.querySelector<HTMLElement>(selector)!.dispatchEvent(event);
}

const elapse = (ms = 40_000) => vi.advanceTimersByTimeAsync(ms);

function setup(current: Partial<QueueItem> = {}, state: Partial<AppState> = {}) {
  const visited: string[] = [];
  const messages: string[] = [];
  const logger = new Logger();
  logger.addSink({ write: (m) => messages.push(m) });
  const reportStatus = vi.fn(async (_id: string, _report: unknown, _resume?: string | null) => ({ ok: true as const }));
  let captcha = false;
  const ctx = {
    state: Object.assign(new AppState(), { queueRunning: true, queueOpened: true, queueTried: ["1"], queueCurrent: { ...item("1"), ...current } }, state),
    config: { ...DEFAULT_CONFIG, submitMode: "manual" as "dry" | "manual" | "auto" },
    storage: new MemoryStorage(),
    logger,
    limit: new DailyLimit(new MemoryStorage(), 10),
    panel: { setStep: vi.fn(), setQueueActive: vi.fn(), setQueueWaiting: vi.fn(), setMarkingRead: vi.fn() },
    backend: {
      getQueue: async () => ({ ok: true, items: [item("1"), item("2")] }),
      getResumes: async () => ({ ok: true, resumes: [{ name: ".NET", match: "C# .NET" }] }),
      reportStatus,
      reportEvent: async () => ({ ok: true }),
    },
    captcha: { waitUntilClear: async () => false, consumeHit: () => captcha },
    archive: { check: async () => ({ state: "open" }) },
    probe: { check: async () => ({ state: "form" }) },
    nav: { url: () => location.href, go: (to: string) => void visited.push(to) },
    tab: { self: null, isOpen: async () => true },
    failures: { save: async () => {}, keepSteps: async () => {} },
    persist: vi.fn(async () => {}),
  } as unknown as StepContext;
  const queue = new QueueStep(ctx);
  // Те же связи, что в Controller
  ctx.pipeline = new ApplyPipeline({
    logger,
    letters: new StaticTemplateProvider(() => "Здравствуйте!"),
    resumes: new ResumeSelector(logger),
    onApplied: async () => {},
    onChange: async () => {},
    dryRun: () => isDryRun(ctx.state.queueRunning, ctx.config.submitMode),
    manual: () => ctx.config.submitMode === "manual",
    onReady: () => queue.ready(),
    declined: () => queue.declined,
    active: (v) => isQueueOn(ctx.state.queueRunning, ctx.state.queueCurrent, v.link),
    captchaHit: () => captcha,
    onSubmit: () => markSubmitted(ctx),
  });
  const waiting = () => vi.mocked(ctx.panel.setQueueWaiting).mock.lastCall?.[0] ?? null;
  return { ctx, queue, visited, messages, reportStatus, waiting, hitCaptcha: () => (captcha = true) };
}

// Страница загрузилась, очередь заполнила форму и ждёт
async function filled(form: FormOptions = {}, current: Partial<QueueItem> = {}) {
  setUrl(FORM("1"));
  renderResponsePage(form);
  const env = setup(current);
  void env.queue.resume();
  await elapse();
  return env;
}

beforeEach(() => {
  vi.useFakeTimers();
  // Полдень по Москве: часы теста идут вперёд, и около полуночи дневной счётчик начинался бы заново
  vi.setSystemTime(new Date("2026-12-22T09:00:00Z"));
  resetSubmits();
  document.body.innerHTML = "";
  Element.prototype.scrollIntoView ??= () => {};
});
afterEach(async () => {
  await elapse();
  vi.useRealTimers();
});

describe("Очередь «нажимаю сам» (#207)", () => {
  it("заполняет форму и ждёт сколько угодно: сама не нажимает, ничего не сообщает и дальше не идёт", async () => {
    const env = await filled();
    await elapse(3_600_000);

    expect(resumeTitle()).toContain("C# .NET");
    expect(letterValue()).toBe("Здравствуйте!");
    expect(submits).toBe(0);
    expect(env.waiting()).toBe("form");
    expect(env.ctx.state.queueCurrent?.waiting).toBe(true);
    expect(env.reportStatus).not.toHaveBeenCalled();
    expect(env.visited).toEqual([]);
    expect(await env.ctx.limit.count()).toBe(0);
    env.ctx.state.queueRunning = false;
  });

  it("нажатие человека: одно, учтено в лимитах сразу, статус Applied, следующая вакансия", async () => {
    const env = await filled();
    press();
    await vi.advanceTimersByTimeAsync(0);
    expect(env.ctx.state.queueSubmitted).toBe("1");
    expect(await env.ctx.limit.count()).toBe(1);

    await elapse();
    expect(submits).toBe(1);
    expect(env.ctx.state.queueRunApplied).toBe(1);
    expect(env.reportStatus.mock.calls.map((c) => [c[0], c[1]])).toEqual([["1", { status: "Applied", reason: null }]]);
    expect(env.visited).toEqual([FORM("2")]);
    expect(env.waiting()).toBeNull();
  });

  it("клик скрипта страницы человеком не считается", async () => {
    const env = await filled({ afterSubmit: "nothing" });
    document.getElementById("submit")!.click();
    await elapse();
    expect(env.ctx.state.queueSubmitted).toBeNull();
    expect(env.waiting()).toBe("form");
    env.ctx.state.queueRunning = false;
  });

  it("человек нажал раньше, чем форма заполнилась, — второго нажатия нет", async () => {
    setUrl(FORM("1"));
    renderResponsePage();
    const env = setup();
    void env.queue.resume();
    await vi.advanceTimersByTimeAsync(700);
    press();
    await elapse();
    expect(submits).toBe(1);
    expect(await env.ctx.limit.count()).toBe(1);
    expect(env.reportStatus.mock.calls.map((c) => c[1])).toEqual([{ status: "Applied", reason: null }]);
  });

  it("неактивная кнопка — ждёт человека, а не останавливает очередь", async () => {
    const env = await filled({ submitDisabled: true });
    expect(env.ctx.state.queueRunning).toBe(true);
    expect(env.waiting()).toBe("form");
    env.ctx.state.queueRunning = false;
  });

  it("hh.ru форму не принял — ждёт дальше, повторное нажатие учитывается один раз", async () => {
    const env = await filled({ afterSubmit: "nothing" });
    press();
    await elapse();
    expect(env.reportStatus).not.toHaveBeenCalled();
    expect(env.waiting()).toBe("form");

    document.getElementById("submit")!.onclick = () => void (document.body.innerHTML = `<main><div data-qa="already-responded-text">Вы откликнулись</div></main>`);
    press();
    await elapse();
    expect(await env.ctx.limit.count()).toBe(1);
    expect(env.reportStatus.mock.calls.map((c) => c[1])).toEqual([{ status: "Applied", reason: null }]);
  });

  it("«Пропустить»: статус Skipped, лимиты не тратятся — даже если нажатие hh.ru не принял", async () => {
    const env = await filled({ afterSubmit: "nothing" });
    press();
    await elapse();
    expect(await env.ctx.limit.count()).toBe(1);

    await env.queue.skip();
    await elapse();
    expect(env.reportStatus.mock.calls.map((c) => c[1])).toEqual([{ status: "Skipped", reason: "пропущено вами на форме отклика" }]);
    expect(await env.ctx.limit.count()).toBe(0);
    expect(env.ctx.state.queueRunApplied).toBe(0);
    expect(env.visited).toEqual([FORM("2")]);
  });

  it("остановка очереди и включённый пробный режим прекращают ожидание без статуса", async () => {
    const stopped = await filled();
    await stopped.queue.toggle();
    await elapse();
    expect(stopped.reportStatus).not.toHaveBeenCalled();
    expect(stopped.visited).toEqual([]);

    const dry = await filled();
    dry.ctx.config.submitMode = "dry";
    await elapse();
    expect(dry.reportStatus).not.toHaveBeenCalled();
    expect(dry.visited).toEqual([FORM("2")]);
    expect(submits).toBe(0);
  });

  it("переключили на «авто», пока форма ждёт, — эту вакансию всё равно отправляет человек", async () => {
    const env = await filled();
    env.ctx.config.submitMode = "auto";
    await elapse();
    expect(submits).toBe(0);
    press();
    await elapse();
    expect(submits).toBe(1);
    expect(env.reportStatus).toHaveBeenCalledTimes(1);
  });

  it("капча во время ожидания: очередь стоит, статус не меняется", async () => {
    const env = await filled();
    showCaptcha();
    env.hitCaptcha();
    await elapse();
    expect(env.ctx.state.queueRunning).toBe(false);
    expect(env.messages.at(-1)).toContain("«Отправить» не нажата");
    expect(env.reportStatus).not.toHaveBeenCalled();
  });
});

describe("Перезагрузка и уход со страницы (#207)", () => {
  it("перезагрузка: форма заполняется снова и ждёт", async () => {
    const env = await filled({}, { waiting: true });
    expect(env.waiting()).toBe("form");
    expect(letterValue()).toBe("Здравствуйте!");
    expect(submits).toBe(0);
    expect(env.reportStatus).not.toHaveBeenCalled();
    env.ctx.state.queueRunning = false;
  });

  it("после нажатия hh.ru загрузил страницу с «Вы откликнулись» — Applied, второй раз не учитывается", async () => {
    setUrl("https://hh.ru/vacancy/1");
    renderResponsePage({ responded: true });
    const env = setup({ waiting: true }, { queueSubmitted: "1" });
    void env.queue.resume();
    await elapse();
    expect(env.reportStatus.mock.calls.map((c) => c[1])).toEqual([{ status: "Applied", reason: null }]);
    expect(await env.ctx.limit.count()).toBe(0);
  });

  it("нажатие замечено не было, но отклик ушёл — учитывается в лимитах", async () => {
    const env = await filled({ responded: true }, { waiting: true });
    expect(env.reportStatus.mock.calls.map((c) => c[1])).toEqual([{ status: "Applied", reason: null }]);
    expect(await env.ctx.limit.count()).toBe(1);
  });

  it("нажали, hh.ru не принял, страницу перезагрузили — форма снова ждёт, Failed не ставится", async () => {
    setUrl(FORM("1"));
    renderResponsePage();
    const env = setup({ waiting: true }, { queueSubmitted: "1", queueRunApplied: 1 });
    await env.ctx.limit.increment();
    void env.queue.resume();
    await elapse();
    expect(env.waiting()).toBe("form");
    expect(env.reportStatus).not.toHaveBeenCalled();
    expect(await env.ctx.limit.count()).toBe(0);
    env.ctx.state.queueRunning = false;
  });

  it.each([
    ["страница работодателя", "https://hh.ru/employer/5"],
    ["страница вакансии", "https://hh.ru/vacancy/1"],
    ["чаты", "https://hh.ru/applicant/negotiations"],
  ])("ушёл с формы: %s — очередь ждёт решения, «Открыть форму» возвращает", async (_name, url) => {
    setUrl(url);
    document.body.innerHTML = "<main><h1>Страница</h1></main>";
    const env = setup({ waiting: true });
    void env.queue.resume();
    await elapse();
    expect(env.waiting()).toBe("away");
    expect(env.ctx.state.queueRunning).toBe(true);
    expect(env.reportStatus).not.toHaveBeenCalled();
    expect(env.visited).toEqual([]);

    void env.queue.reopen();
    void env.queue.reopen();
    await elapse();
    expect(env.visited).toEqual([FORM("1")]);
  });

  it("ушёл с формы и пропустил: Skipped один раз, следующая вакансия", async () => {
    setUrl("https://hh.ru/employer/5");
    const env = setup({ waiting: true });
    void env.queue.resume();
    await elapse();
    void env.queue.skip();
    void env.queue.skip();
    await elapse();
    expect(env.reportStatus).toHaveBeenCalledTimes(1);
    expect(env.visited).toEqual([FORM("2")]);
  });
});
