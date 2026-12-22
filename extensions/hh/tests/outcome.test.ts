import { afterEach, beforeEach, describe, expect, it } from "vitest";
import { detectApplyOutcome, hhLimitSignal, isAlreadyRespondedOnPage, isChatAfterSubmit, isHhLimitReached, isOutlineDetected } from "../src/apply/outcome-detector";
import { HH_LIMIT_BLOCK, HH_LIMIT_ERROR, renderResponsePage } from "./fixtures/response-form";

const setUrl = (url: string) => (window as unknown as { happyDOM: { setURL(url: string): void } }).happyDOM.setURL(url);

describe("outcome detector", () => {
  beforeEach(() => {
    document.body.innerHTML = "";
  });

  it("detects outline in modal", () => {
    document.body.innerHTML = `<div data-qa="vacancy-response-popup">Для отклика необходимо ответить на несколько вопросов</div>`;
    expect(isOutlineDetected()).toBe(true);
    expect(detectApplyOutcome()).toBe("outline");
  });

  it("detects regular modal", () => {
    document.body.innerHTML = `<div data-qa="vacancy-response-popup">Резюме</div>`;
    expect(detectApplyOutcome()).toBe("modal");
  });

  it("detects letter place", () => {
    document.body.innerHTML = `<button data-qa="vacancy-response-letter-toggle">Приложить письмо</button>`;
    expect(detectApplyOutcome()).toBe("letter");
  });

  it("ignores response markers in similar vacancies and text outside the current response controls", () => {
    document.body.innerHTML = `<main>
      <button data-qa="vacancy-response-link-top">Откликнуться</button>
      <div data-qa="vacancy-description">Вы откликнулись на похожую вакансию?</div>
      <article data-qa="vacancy-serp__vacancy">
        <span data-qa="vacancy-serp__vacancy_responded">Вы откликнулись</span>
        <span data-qa="already-responded-text">Вы откликнулись</span>
      </article>
    </main>`;
    expect(isAlreadyRespondedOnPage()).toBe(false);
  });

  it("accepts response text inside the current vacancy action", () => {
    document.body.innerHTML = `<button data-qa="vacancy-response-link-top">Вы откликнулись</button>`;
    expect(isAlreadyRespondedOnPage()).toBe(true);
  });

  // #110: после отправки hh.ru показывает метку не в кнопке отклика — строгая проверка записывала ушедший отклик в неудачи
  it("accepts a short response label outside the response controls", () => {
    document.body.innerHTML = `<main>
      <div class="vacancy-actions"><span>Вы откликнулись</span><a href="/chat/1">Чат</a></div>
      <div data-qa="vacancy-description">Описание</div>
    </main>`;
    expect(isAlreadyRespondedOnPage()).toBe(true);
  });

  it("ignores long text and similar-vacancy blocks that mention the response", () => {
    document.body.innerHTML = `<main>
      <p>Если Вы откликнулись на эту вакансию раньше, работодатель увидит ваше резюме в общем списке откликов без повторной отправки.</p>
      <section data-qa="vacancy-view-similar"><div><span>Вы откликнулись</span></div></section>
    </main>`;
    expect(isAlreadyRespondedOnPage()).toBe(false);
  });

  it("treats a chat page after submit as sent", () => {
    expect(isChatAfterSubmit("https://hh.ru/chat/123")).toBe(true);
    expect(isChatAfterSubmit("https://hh.ru/applicant/negotiations")).toBe(true);
    expect(isChatAfterSubmit("https://hh.ru/applicant/vacancy_response?vacancyId=1")).toBe(false);
  });

  it("распознаёт дневной лимит откликов hh.ru (#96)", () => {
    document.body.innerHTML = `<div role="alert">Вы исчерпали лимит откликов, попробуйте отправить отклик позднее</div>`;
    expect(isHhLimitReached()).toBe(true);
    document.body.innerHTML = `<div data-qa="negotiations-limit-exceeded-error">Ошибка</div>`;
    expect(isHhLimitReached()).toBe(true);
    document.body.innerHTML = `<div data-qa="vacancy-description">Без лимита на обучение, много откликов от клиентов</div>`;
    expect(isHhLimitReached()).toBe(false);
  });

  describe("#168: признаки страницы без ложных срабатываний", () => {
    beforeEach(() => setUrl("https://hh.ru/applicant/vacancy_response?vacancyId=1"));
    afterEach(() => setUrl("about:blank"));

    it("до клика короткая метка «Вы откликнулись» вне data-qa не даёт исход «откликнулись»", () => {
      renderResponsePage();
      document.body.insertAdjacentHTML("afterbegin", `<div class="notice"><span>Вы откликнулись</span></div>`);
      expect(detectApplyOutcome()).toBe("response");
      // После клика тот же текст — подтверждение (#110)
      expect(isAlreadyRespondedOnPage()).toBe(true);
    });

    it("до клика точный признак hh.ru — «откликнулись»", () => {
      renderResponsePage({ responded: true });
      expect(detectApplyOutcome()).toBe("responded");
    });

    it("лимит не ищется в скриптах, скрытых блоках и тексте работодателя", () => {
      renderResponsePage({ questionnaire: true });
      document.body.insertAdjacentHTML("beforeend", `<script>window.i18n = {"limit": "Вы исчерпали лимит откликов"}</script>
        <div hidden>Вы исчерпали лимит откликов</div>`);
      document.querySelector('[data-qa="task-question"]')!.insertAdjacentHTML("beforeend", " Мы принимаем не более 3 откликов от кандидата");
      expect(isHhLimitReached()).toBe(false);
    });

    it("лимит в видимом уведомлении — текстовый признак, блок с кодом ошибки — точный", () => {
      renderResponsePage();
      document.body.insertAdjacentHTML("beforeend", `<div role="alert">Вы исчерпали лимит откликов</div>`);
      expect(hhLimitSignal()).toBe("text");
      document.body.insertAdjacentHTML("beforeend", `<div data-qa="negotiations-limit-exceeded">Ошибка</div>`);
      expect(hhLimitSignal()).toBe("code");
    });
  });

  it("настоящие текст и разметка лимита hh.ru (#181)", () => {
    document.body.innerHTML = `<main>${HH_LIMIT_BLOCK}</main>`;
    expect(hhLimitSignal()).toBe("code");
    document.body.innerHTML = `<main>${HH_LIMIT_ERROR}</main>`;
    expect(hhLimitSignal()).toBe("text");
  });

  it("returns null on empty page", () => {
    expect(detectApplyOutcome()).toBeNull();
  });
});
