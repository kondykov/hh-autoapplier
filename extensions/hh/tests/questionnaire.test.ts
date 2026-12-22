import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { BackendClient } from "../src/api/client";
import { ApplyPipeline, type ApplyResult } from "../src/apply/pipeline";
import type { Vacancy } from "../src/core/state";
import { getCoverLetterField } from "../src/dom/cover-letter";
import { Logger } from "../src/infra/logger";
import { StaticTemplateProvider } from "../src/letters/letter-provider";
import { fillQuestionnaire, toServerQuestions, type QuestionAnswer } from "../src/questions/fill";
import { ResumeSelector } from "../src/resume/selector";
import { letterValue, OWN_QUESTION, ownQuestionBlock, QUESTIONS, renderResponsePage, resetSubmits, submits } from "./fixtures/response-form";

const setUrl = (url: string) => (window as unknown as { happyDOM: { setURL(url: string): void } }).happyDOM.setURL(url);

const ANSWERS: QuestionAnswer[] = [
  { question: QUESTIONS.solid, answer: ["Dependency Inversion Principle"] },
  { question: QUESTIONS.agree, answer: ["Да"] },
  { question: QUESTIONS.salary, answer: ["от 250 000 ₽"] },
];

const checked = (value: string) => document.querySelector<HTMLInputElement>(`input[value="${value}"]`)!.checked;
const salary = () => document.querySelector<HTMLTextAreaElement>('textarea[name="task_3_text"]')!.value;

beforeEach(() => {
  setUrl("https://hh.ru/applicant/vacancy_response?vacancyId=1");
  resetSubmits();
});

describe("fillQuestionnaire", () => {
  // Клики — с паузой как у человека: таймеры прокручиваются
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  async function fill(answers: QuestionAnswer[]) {
    const result = fillQuestionnaire(answers);
    await vi.runAllTimersAsync();
    return result;
  }

  it("отмечает варианты по тексту и пишет ответ в текстовое поле", async () => {
    renderResponsePage({ questionnaire: true });
    expect(await fill(ANSWERS)).toEqual({ ok: true, missing: [] });
    expect([checked("11"), checked("12"), checked("21"), checked("22")]).toEqual([false, true, true, false]);
    expect(salary()).toBe("от 250 000 ₽");
  });

  it("сверяет вопрос и вариант без учёта регистра и пробелов; нет ответа или варианта — не ok", async () => {
    renderResponsePage({ questionnaire: true });
    const result = await fill([
      { question: `  ${QUESTIONS.solid.toUpperCase()} `, answer: ["dependency  inversion principle"] },
      { question: QUESTIONS.agree, answer: ["Возможно"] },
    ]);
    expect(checked("12")).toBe(true);
    expect(result).toEqual({ ok: false, missing: [QUESTIONS.agree, QUESTIONS.salary] });
  });

  it("заранее отмеченный чекбокс вне ответа снимается, отмеченный в ответе — остаётся", async () => {
    renderResponsePage({ questionnaire: true });
    document.querySelector<HTMLInputElement>('input[value="21"]')!.checked = true;
    document.querySelector<HTMLInputElement>('input[value="22"]')!.checked = true;

    expect((await fill([ANSWERS[0], { question: QUESTIONS.agree, answer: ["Нет"] }, ANSWERS[2]])).ok).toBe(true);
    expect([checked("21"), checked("22")]).toEqual([false, true]);
  });

  it("вариант ответа не найден — чекбоксы не трогает", async () => {
    renderResponsePage({ questionnaire: true });
    document.querySelector<HTMLInputElement>('input[value="21"]')!.checked = true;

    await fill([ANSWERS[0], { question: QUESTIONS.agree, answer: ["Возможно"] }, ANSWERS[2]]);
    expect(checked("21")).toBe(true);
  });

  it("блоков вопросов нет — не ok, даже если ответы есть", async () => {
    document.body.innerHTML = `<div data-qa="employer-asking-for-test"></div>`;
    expect(await fill(ANSWERS)).toEqual({ ok: false, missing: [] });
  });

  describe("«Свой вариант» с текстом (#202)", () => {
    const own = () => document.querySelector<HTMLTextAreaElement>('textarea[name="task_4_text"]')!.value;
    const show = (type: "radio" | "checkbox", label?: string) => (document.body.innerHTML = `<main>${ownQuestionBlock(type, label)}</main>`);
    const answer = (...values: string[]) => fill([{ question: OWN_QUESTION, answer: values }]);

    it("пункт помечается для сервера; обычный вопрос с вариантами — нет", () => {
      show("radio");
      expect(toServerQuestions()).toEqual([
        { question: OWN_QUESTION, type: "Radio", options: ["От друзей", "Из рекламы", "Свой вариант"], ownOption: "Свой вариант" },
      ]);
    });

    it("подпись «Другое» с полем — тоже свой вариант; без поля — обычный", () => {
      show("radio", "Другое");
      document.querySelector('input[value="open"]')!.setAttribute("value", "43");
      expect(toServerQuestions()[0].ownOption).toBe("Другое");
      document.querySelector("textarea")!.remove();
      expect(toServerQuestions()[0].ownOption).toBeUndefined();
    });

    it("выбирает пункт и вписывает текст, двоеточие внутри текста сохраняется", async () => {
      show("radio");
      expect(await answer("Свой вариант: с конференции: DotNext")).toEqual({ ok: true, missing: [] });
      expect(checked("open")).toBe(true);
      expect(own()).toBe("с конференции: DotNext");
    });

    it("вместе с обычными вариантами чекбокса", async () => {
      show("checkbox", "Другое:");
      expect((await answer("От друзей", "Другое: с конференции")).ok).toBe(true);
      expect([checked("41"), checked("42"), checked("open"), own()]).toEqual([true, false, true, "с конференции"]);
    });

    it.each(["Свой вариант", "Свой вариант:", "Свой вариант:  "])("без текста («%s») — не ok, пункт не выбирается", async (value) => {
      show("radio");
      expect(await answer(value)).toEqual({ ok: false, missing: [OWN_QUESTION] });
      expect(checked("open")).toBe(false);
    });

    it("поле не нашлось — не ok", async () => {
      show("radio");
      document.querySelector("textarea")!.remove();
      expect((await answer("Свой вариант: с конференции")).ok).toBe(false);
    });

    it("готовый вариант — поле остаётся пустым", async () => {
      show("radio");
      expect((await answer("Из рекламы")).ok).toBe(true);
      expect(own()).toBe("");
    });
  });

  it("поле ответа анкеты не принимается за поле письма", () => {
    renderResponsePage({ questionnaire: true });
    expect(getCoverLetterField()).toBeNull();
  });

  it("вопросы для сервера — с типами backend", () => {
    renderResponsePage({ questionnaire: true });
    expect(toServerQuestions()).toEqual([
      { question: QUESTIONS.solid, type: "Radio", options: ["Single Responsibility Principle", "Dependency Inversion Principle"] },
      { question: QUESTIONS.agree, type: "Checkbox", options: ["Да", "Нет"] },
      { question: QUESTIONS.salary, type: "Text", options: [] },
    ]);
  });
});

describe("ApplyPipeline: анкета с ответами backend", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function pipeline(dryRun: boolean) {
    const logger = new Logger();
    const p = new ApplyPipeline({
      logger,
      letters: new StaticTemplateProvider(() => "Письмо"),
      resumes: new ResumeSelector(logger),
      onApplied: vi.fn(async () => {}),
      onChange: vi.fn(async () => {}),
      dryRun: () => dryRun,
      manual: () => false,
      onReady: async () => {},
      declined: () => false,
      active: () => true,
      captchaHit: () => false,
      onSubmit: async () => {},
    });
    return { p };
  }

  const vacancy = (answers?: QuestionAnswer[]): Vacancy => ({
    title: "Разработчик C# .NET", company: "Acme", link: "", resume: ".NET", resumeMatch: "C# .NET", answers,
  });

  async function run(promise: Promise<ApplyResult>): Promise<ApplyResult> {
    await vi.runAllTimersAsync();
    return promise;
  }

  it("без ответов — анкета, как раньше", async () => {
    renderResponsePage({ questionnaire: true });
    const { p } = pipeline(false);
    expect(await run(p.applyOnPage(vacancy()))).toBe("outline");
    expect(submits).toBe(0);
  });

  it("с ответами: заполняет анкету, письмо — в поле письма, пробный режим не отправляет", async () => {
    renderResponsePage({ questionnaire: true });
    const { p } = pipeline(true);
    expect(await run(p.applyOnPage(vacancy(ANSWERS)))).toBe("dry_run");
    expect(checked("12")).toBe(true);
    expect(salary()).toBe("от 250 000 ₽");
    expect(letterValue()).toBe("Письмо");
    expect(submits).toBe(0);
  });

  it("с ответами: отправляет", async () => {
    renderResponsePage({ questionnaire: true });
    const { p } = pipeline(false);
    expect(await run(p.applyOnPage(vacancy(ANSWERS)))).toBe("success");
    expect(submits).toBe(1);
  });

  it("анкета только по employer-asking-for-test, без блоков вопросов — старые ответы не отправляет", async () => {
    renderResponsePage({ questionnaire: true });
    for (const body of Array.from(document.querySelectorAll('[data-qa="task-body"]'))) body.remove();
    const { p } = pipeline(false);
    expect(await run(p.applyOnPage(vacancy(ANSWERS)))).toBe("outline");
    expect(submits).toBe(0);
  });

  it("анкета на странице не совпала с ответами — не отправляет", async () => {
    renderResponsePage({ questionnaire: true });
    const { p } = pipeline(false);
    expect(await run(p.applyOnPage(vacancy(ANSWERS.slice(0, 2))))).toBe("outline");
    expect(submits).toBe(0);
  });
});

describe("BackendClient: анкеты", () => {
  it("ответы приходят с очередью, только если отвечено на всё", async () => {
    const body = JSON.stringify([
      { id: "1", title: "C#", company: "Acme", resumeProfile: ".NET", questions: [{ question: "Q", type: "Radio", options: ["A"], answer: ["A"] }] },
      { id: "2", title: "C#", company: "Acme", resumeProfile: ".NET", questions: [{ question: "Q", type: "Text", options: [], answer: [] }] },
      { id: "3", title: "C#", company: "Acme", resumeProfile: ".NET", questions: [] },
    ]);
    const res = await new BackendClient(async () => ({ status: 200, body })).getQueue();
    expect(res.ok && res.items.map((i) => i.answers)).toEqual([[{ question: "Q", answer: ["A"] }], undefined, undefined]);
  });

  it("отправляет вопросы анкеты", async () => {
    const calls: unknown[] = [];
    const client = new BackendClient(async (req) => {
      calls.push(req);
      return { status: 200, body: "{}" };
    });
    const questions = [{ question: "Q", type: "Text", options: [] }];
    expect(await client.submitQuestionnaire("5", questions)).toEqual({ ok: true });
    expect(calls[0]).toEqual({ type: "hh-api", path: "/api/vacancies/5/questionnaire", method: "POST", body: { questions } });
  });
});

describe("BackendClient: события для Telegram", () => {
  it("отправляет событие; недоступный сервер — ошибка, а не исключение", async () => {
    const calls: unknown[] = [];
    const client = new BackendClient(async (req) => {
      calls.push(req);
      return { status: 200, body: '{"notified":true}' };
    });
    expect(await client.reportEvent("Captcha", "https://hh.ru/vacancy/1")).toEqual({ ok: true });
    expect(calls[0]).toEqual({ type: "hh-api", path: "/api/events", method: "POST", body: { kind: "Captcha", message: "https://hh.ru/vacancy/1" } });

    const offline = new BackendClient(async () => { throw new Error("нет фона"); });
    expect(await offline.reportEvent("DailyLimit")).toEqual({ ok: false, error: "сервер недоступен: нет фона" });
  });
});
