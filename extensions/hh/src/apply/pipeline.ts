import { DELAYS, pause, wait } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import type { Vacancy } from "../core/state";
import { qs } from "../dom/query";
import type { Logger } from "../infra/logger";
import type { ResumeSelector } from "../resume/selector";
import type { LetterProvider } from "../letters/letter-provider";
import { fillQuestionnaire } from "../questions/fill";
import { isAlreadyRespondedOnPage, isDelivered, isChatAfterSubmit, isHhLimitReached, isOutlineDetected, waitForApplyOutcome, type ApplyOutcome } from "./outcome-detector";
import { attachLateLetter, attachLetterAndSubmit } from "./submit";
import { humanClick } from "../dom/input";

// stopped — очередь остановили (или перезапустили с другой вакансией), пока конвейер работал: ничего не отправлено.
// captcha — посреди отклика появилась капча: дальше без человека не идём. «Отправить» не нажата, либо капча появилась сразу после нажатия и отклик мог уйти.
// archived — вакансия в архиве (#70): определяет очередь до конвейера, «Отправить» не нажимается
// unavailable — вакансию закрыл hh.ru (#99), тоже до конвейера
// external — отклик только на сайте работодателя (#94), тоже до конвейера
// quick — hh.ru отправил бы резюме сразу, без выбора (#201), а какое — неизвестно: страница не открывается, тоже до конвейера
// limit — дневной лимит откликов hh.ru (#96): отклик не ушёл, очередь останавливается
export type ApplyResult = "limit" | "success" | "outline" | "skipped" | "disabled" | "unclear" | "failed" | "dry_run" | "stopped" | "captcha" | "archived" | "unavailable" | "external" | "quick";

type Halt = "stopped" | "captcha";

export interface PipelineDeps {
  logger: Logger;
  letters: LetterProvider;
  resumes: ResumeSelector;
  onApplied: (vacancy: Vacancy) => Promise<void>;
  onChange: () => Promise<void>;
  // Пробный режим: всё, кроме нажатия «Отправить»
  dryRun: () => boolean;
  // Очередь всё ещё ведёт эту вакансию: проверяется перед каждым шагом и перед нажатием «Отправить»
  active: (vacancy: Vacancy) => boolean;
  // Капча появлялась с прошлой проверки (CaptchaGuard.consumeHit): проверяется там же, где active
  captchaHit: () => boolean;
  // Сразу перед нажатием «Отправить»: отметка «отправлено» и лимиты — до клика, страница может смениться сразу после
  onSubmit: (vacancy: Vacancy) => Promise<void>;
}

// Отклик на странице /applicant/vacancy_response (режим «из очереди»): форма уже открыта
export class ApplyPipeline {
  constructor(private deps: PipelineDeps) {}

  async applyOnPage(vacancy: Vacancy): Promise<ApplyResult> {
    const outcome = await waitForApplyOutcome();
    if (isHhLimitReached()) return this.limitReached();
    return this.resolve(vacancy, outcome);
  }

  private async resolve(vacancy: Vacancy, outcome: ApplyOutcome): Promise<ApplyResult> {
    const { logger } = this.deps;
    logger.log(`Исход отклика: ${outcome}`);

    // Анкета с ответами backend заполняется ниже, после выбора резюме; без ответов — в «Аутлайн»
    const questionnaire = outcome === "outline";
    if (questionnaire && !vacancy.answers?.length) return this.saveOutline(vacancy);
    if (outcome === "responded") {
      if (isDelivered()) {
        logger.log("hh.ru отправил резюме сам, без формы", "warn");
        await this.addLateLetter(vacancy);
      }
      await this.deps.onApplied(vacancy);
      return "success";
    }
    if (outcome === "none") {
      logger.log("Форма отклика не появилась, пропускаю", "warn");
      return "skipped";
    }

    let halt = this.halt(vacancy);
    if (halt) return this.halted(halt);
    const chosen = await this.deps.resumes.choose(vacancy);
    if (chosen.failed) {
      const close = qs<HTMLElement>(SELECTORS.responseModalClose);
      if (close) await humanClick(close);
      return "failed";
    }
    halt = this.halt(vacancy);
    if (halt) return this.halted(halt);
    if (questionnaire) {
      const filled = await fillQuestionnaire(vacancy.answers ?? []);
      if (!filled.ok) {
        // Анкета на странице не совпала с ответами (работодатель её поменял) — не отправляем
        logger.log(filled.missing.length ? `Анкета: нет ответа на ${filled.missing.length} вопр.: ${filled.missing.join(" | ").slice(0, 200)}` : "Анкета: блоки вопросов не найдены — не отправляю", "warn");
        return this.saveOutline(vacancy);
      }
      logger.log("Анкета заполнена ответами с сервера", "success");
      await pause(DELAYS.small);
    }
    const letter = await this.deps.letters.getLetter(vacancy);
    halt = this.halt(vacancy);
    if (halt) return this.halted(halt);
    // Перечитывается перед самым кликом: остановка очереди или капча за время паузы — не отправлять
    const dryRun = () => {
      halt = this.halt(vacancy);
      return this.deps.dryRun() || halt !== null;
    };
    const result = await attachLetterAndSubmit(letter, logger, dryRun, questionnaire, () => this.deps.onSubmit(vacancy), () => this.deps.captchaHit());
    if (result === "dry_run" && halt) return this.halted(halt);
    switch (result) {
      case "captcha":
        return this.captchaAfterSubmit();
      case "limit":
        return this.limitReached();
      case "outline":
        return this.saveOutline(vacancy);
      case "success":
        await this.deps.onApplied(vacancy);
        return "success";
      case "disabled":
        return "disabled";
      case "dry_run":
        return "dry_run";
      case "pending_response":
        return this.afterPageChange(vacancy);
      case "unclear":
        logger.log('Отклик не подтверждён, добавляю в "Непонятное"', "warn");
        return "unclear";
      default:
        return "failed";
    }
  }

  // Отклик ушёл без формы (#201): письмо — вдогонку, если hh.ru это предлагает. Ошибка здесь не отменяет отправленный отклик
  async addLateLetter(vacancy: Vacancy): Promise<void> {
    const allowed = () => !this.deps.dryRun() && this.deps.active(vacancy);
    if (!allowed()) {
      this.deps.logger.log("Письмо к отправленному отклику не приложено: пробный режим или очередь остановлена", "warn");
      return;
    }
    try {
      await attachLateLetter(await this.deps.letters.getLetter(vacancy), this.deps.logger, allowed);
    } catch (e) {
      this.deps.logger.log(`Письмо к отправленному отклику не приложено: ${(e as Error).message}`, "warn");
    }
  }

  // «Отправить» уже нажата, и hh.ru сменил страницу: второй отправки не бывает (#50) — только исход новой страницы.
  // Анкета — вопросы на сервер; «Вы откликнулись» — отклик; иначе отклик мог уйти — «Непонятное»
  private async afterPageChange(vacancy: Vacancy, timeoutMs = 8000): Promise<ApplyResult> {
    this.deps.logger.log("После отправки страница сменилась — жду исход без повторного нажатия");
    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      if (this.deps.captchaHit()) return this.captchaAfterSubmit();
      if (isHhLimitReached()) return this.limitReached();
      if (isOutlineDetected()) return this.saveOutline(vacancy);
      if (isAlreadyRespondedOnPage() || isChatAfterSubmit()) {
        await this.deps.onApplied(vacancy);
        return "success";
      }
      await wait(300);
    }
    if (this.deps.captchaHit()) return this.captchaAfterSubmit();
    this.deps.logger.log('Отклик не подтверждён, добавляю в "Непонятное"', "warn");
    return "unclear";
  }

  private captchaAfterSubmit(): ApplyResult {
    this.deps.logger.log("Капча после нажатия «Отправить» — отклик мог уйти, повторно не отправляю", "warn");
    return "captcha";
  }

  private limitReached(): ApplyResult {
    this.deps.logger.log("hh.ru: дневной лимит откликов исчерпан — отклик не ушёл", "warn");
    return "limit";
  }

  private halt(vacancy: Vacancy): Halt | null {
    if (!this.deps.active(vacancy)) return "stopped";
    if (this.deps.captchaHit()) return "captcha";
    return null;
  }

  private halted(halt: Halt): ApplyResult {
    this.deps.logger.log(halt === "captcha" ? "Капча посреди отклика — «Отправить» не нажата" : "Очередь остановлена — отклик не отправлен", "warn");
    return halt;
  }

  // Очередь сама решает, куда идти дальше: вопросы анкеты — на сервер, затем следующая вакансия
  private async saveOutline(vacancy: Vacancy): Promise<ApplyResult> {
    this.deps.logger.log(`Анкета без ответов: "${vacancy.title}"`, "warn");
    await this.deps.onChange();
    return "outline";
  }
}
