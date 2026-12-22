import { DELAYS, pause, wait } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import type { Vacancy } from "../core/state";
import { qs } from "../dom/query";
import type { Logger } from "../infra/logger";
import type { ResumeSelector } from "../resume/selector";
import type { LetterProvider } from "../letters/letter-provider";
import { fillQuestionnaire } from "../questions/fill";
import { hasRespondedMarker, isAlreadyRespondedOnPage, isDelivered, isChatAfterSubmit, isHhLimitReached, isOutlineDetected, waitForApplyOutcome, type ApplyOutcome } from "./outcome-detector";
import { attachLateLetter, attachLetterAndSubmit, submitButtonNow } from "./submit";
import { HumanSubmit, isFormOpen } from "./human-submit";
import { detectPageType } from "../dom/page-type";
import { humanClick } from "../dom/input";

// stopped — очередь остановили (или перезапустили с другой вакансией), пока конвейер работал: ничего не отправлено.
// captcha — посреди отклика появилась капча: дальше без человека не идём. «Отправить» не нажата, либо капча появилась сразу после нажатия и отклик мог уйти.
// archived — вакансия в архиве (#70): определяет очередь до конвейера, «Отправить» не нажимается
// unavailable — вакансию закрыл hh.ru (#99), тоже до конвейера
// external — отклик только на сайте работодателя (#94), тоже до конвейера
// quick — hh.ru отправил бы резюме сразу, без выбора (#201), а какое — неизвестно: страница не открывается, тоже до конвейера
// unopened — не узнать, не отправит ли hh.ru отклик сам при открытии: страница не открывалась, вакансия остаётся в очереди
// declined — режим «нажимаю сам» (#207): человек решил не откликаться
// away — тот же режим: человек ушёл с формы, не отправив; вакансия ждёт его решения
// limit — дневной лимит откликов hh.ru (#96): отклик не ушёл, очередь останавливается
export type ApplyResult = "limit" | "success" | "outline" | "skipped" | "disabled" | "unclear" | "failed" | "dry_run" | "stopped" | "captcha" | "archived" | "unavailable" | "external" | "quick" | "unopened" | "declined" | "away";

type Halt = "stopped" | "captcha";

export interface PipelineDeps {
  logger: Logger;
  letters: LetterProvider;
  resumes: ResumeSelector;
  onApplied: (vacancy: Vacancy) => Promise<void>;
  onChange: () => Promise<void>;
  // Всё, кроме нажатия «Отправить»: пробный режим и «нажимаю сам»
  dryRun: () => boolean;
  // Режим «нажимаю сам» (#207): заполненная форма ждёт, пока «Отправить» нажмёт человек
  manual: () => boolean;
  // Форма заполнена и ждёт человека
  onReady: (vacancy: Vacancy) => Promise<void>;
  // Человек нажал «Пропустить» в панели
  declined: (vacancy: Vacancy) => boolean;
  // Очередь всё ещё ведёт эту вакансию: проверяется перед каждым шагом и перед нажатием «Отправить»
  active: (vacancy: Vacancy) => boolean;
  // Капча появлялась с прошлой проверки (CaptchaGuard.consumeHit): проверяется там же, где active
  captchaHit: () => boolean;
  // Сразу перед нажатием «Отправить» (человек нажал сам — сразу при нажатии): отметка «отправлено» и лимиты, страница может смениться сразу после
  onSubmit: (vacancy: Vacancy) => Promise<void>;
}

// Отклик на странице /applicant/vacancy_response (режим «из очереди»): форма уже открыта
export class ApplyPipeline {
  constructor(private deps: PipelineDeps) {}

  async applyOnPage(vacancy: Vacancy): Promise<ApplyResult> {
    // Нажать могут и не дожидаясь, пока форма заполнится, поэтому следим с самого начала
    let ready = false;
    const human = new HumanSubmit(() => (ready || this.deps.manual()) && this.deps.active(vacancy), () => this.deps.onSubmit(vacancy));
    human.start();
    try {
      const outcome = await waitForApplyOutcome();
      if (isHhLimitReached()) return this.limitReached();
      const result = await this.resolve(vacancy, outcome, human);
      if (result === "success" || result === "limit" || result === "captcha") return result;
      const filled = result === "dry_run" || result === "disabled";
      if (human.pressedAt === null && !(filled && this.deps.manual())) return result;
      ready = true;
      return await this.waitForHuman(vacancy, human);
    } finally {
      human.stop();
    }
  }

  // Режим «нажимаю сам» (#207): форма готова, дальше решает человек. Ждём без срока: запросов к hh.ru ожидание не делает,
  // а после остановки по времени его нажатие осталось бы неучтённым. Расширение здесь ничего не нажимает
  private async waitForHuman(vacancy: Vacancy, human: HumanSubmit): Promise<ApplyResult> {
    const { logger } = this.deps;
    const page = detectPageType();
    if (this.deps.active(vacancy)) await this.deps.onReady(vacancy);
    submitButtonNow()?.scrollIntoView({ block: "center", inline: "center" });
    let closedStreak = 0;
    let lastPress: number | null = null;
    while (true) {
      const pressed = human.pressedAt !== null;
      if (this.deps.captchaHit()) return pressed ? this.captchaAfterSubmit() : this.halted("captcha");
      if (isHhLimitReached()) return this.limitReached();
      if (pressed) {
        await human.mark();
        if (human.pressedAt !== lastPress) logger.log("Вы нажали «Отправить» — жду ответ hh.ru", "step");
        lastPress = human.pressedAt;
        if (detectPageType() !== page) return this.afterPageChange(vacancy);
      }
      closedStreak = human.settling && human.hadForm && !isFormOpen() ? closedStreak + 1 : 0;
      // До нажатия верим только точному признаку (#168)
      if (closedStreak >= 2 || (pressed ? isAlreadyRespondedOnPage() : hasRespondedMarker() || isDelivered())) {
        await human.mark();
        await this.deps.onApplied(vacancy);
        return "success";
      }
      // Ответ на нажатие ещё может прийти: отправленный отклик не бросаем ни при остановке, ни при «Пропустить»
      if (!human.settling) {
        if (!this.deps.active(vacancy)) return this.halted("stopped");
        if (this.deps.declined(vacancy)) return "declined";
        if (!pressed && detectPageType() !== page) return "away";
        // Включили пробный режим: форму никто не ждёт
        if (!pressed && this.deps.dryRun() && !this.deps.manual()) return "dry_run";
      }
      await wait(300);
    }
  }

  private async resolve(vacancy: Vacancy, outcome: ApplyOutcome, human: HumanSubmit): Promise<ApplyResult> {
    const { logger } = this.deps;
    logger.log(`Исход отклика: ${outcome}`);

    // Анкета с ответами backend заполняется ниже, после выбора резюме; без ответов — в «Аутлайн»
    const questionnaire = outcome === "outline";
    if (questionnaire && !vacancy.answers?.length) return this.saveOutline(vacancy);
    if (outcome === "responded") {
      if (isDelivered() && !this.deps.manual()) {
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
      return this.deps.dryRun() || halt !== null || human.pressedAt !== null;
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
