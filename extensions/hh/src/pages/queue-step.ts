import { describeServer, incompatibleMessage, UNKNOWN_VERSION_MESSAGE } from "../api/version";
import type { ApplyResult } from "../apply/pipeline";
import { hhLimitSignal, isAlreadyRespondedOnPage, isChatAfterSubmit, isHhLimitReached } from "../apply/outcome-detector";
import { submitButtonNow } from "../apply/submit";
import { pauseBetween, RANGES, wait } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import type { AppState, Vacancy } from "../core/state";
import type { HumanWait, SubmitMode } from "../shared/panel/model";
import type { PageType } from "../dom/page-type";
import { qs } from "../dom/query";
import { toServerQuestions } from "../questions/fill";
import { isEmployerPage, isPageOf, isQueueFailure, isSignInPage, pickNext, QUEUE_FAIL_LIMIT, responseUrl, toStatusReport, type QueueItem } from "../queue/queue-mode";
import { extractVacancyInfo } from "./vacancy-info";
import { failureOf, markSubmitted, pageOf, reportDailyLimit, stopQueue, unmarkSubmitted, type PageStep, type StepContext } from "./step-context";

// Режим «из очереди»: следующая одобренная вакансия с backend → страница отклика → исход на сервер → следующая
export class QueueStep implements PageStep {
  readonly name = "очередь";

  constructor(private ctx: StepContext) {}

  // Очередь сама решает, что делать на любой странице: открыть текущую вакансию или перейти к следующей
  accepts(_page: PageType, state: AppState): boolean {
    return state.queueRunning && this.owns(state);
  }

  // Очередь ведёт эта вкладка (#51). Вкладка неизвестна (нет фона) или очередь старая, без вкладки, — как раньше
  owns(state: AppState): boolean {
    const self = this.ctx.tab.self;
    return self === null || state.queueTab === null || state.queueTab === self;
  }

  // Вкладку-владельца закрыли (или браузер перезапущен — id вкладок новые): очередь продолжает эта вкладка
  async adoptOrphan(): Promise<void> {
    const { state, tab, logger } = this.ctx;
    if (!state.queueRunning || this.owns(state) || tab.self === null) return;
    if (await tab.isOpen(state.queueTab!)) return;
    state.queueTab = tab.self;
    await this.ctx.persist();
    logger.log("Вкладки, которая вела очередь, больше нет — очередь продолжает эта вкладка", "warn");
  }

  // Необработанная ошибка шага (#52) — очередь на паузу с сообщением, а не «Стоп очередь» без движения
  toggle(): Promise<void> {
    return this.guarded(() => this.doToggle());
  }

  resume(): Promise<void> {
    return this.guarded(() => this.doResume());
  }

  // Вакансия ждёт человека (#207). Не хранится: после загрузки страницы решается заново
  private waiting: HumanWait | null = null;

  // «Пропустить» нажато, пока форма ждёт: читает конвейер
  declined = false;

  private setWaiting(waiting: HumanWait | null): void {
    this.waiting = waiting;
    this.ctx.panel.setQueueWaiting(waiting);
  }

  // Конвейер заполнил форму и ждёт нажатия человека
  async ready(): Promise<void> {
    const { state, panel, logger } = this.ctx;
    const current = state.queueCurrent;
    if (!current) return;
    current.waiting = true;
    this.declined = false;
    this.setWaiting("form");
    panel.setStep(`Очередь: "${current.title}" ждёт вас`);
    logger.log(`"${current.title}": форма заполнена — проверьте её и нажмите «Отправить» на странице или «Пропустить» в панели`, "success");
    await this.ctx.persist();
  }

  // Человек ушёл с формы, не отправив (открыл вакансию, работодателя): статус не трогаем, решать ему
  private async away(current: QueueItem): Promise<void> {
    this.setWaiting("away");
    this.ctx.panel.setStep(`Очередь: "${current.title}" ждёт вас — отклик не отправлен`);
    this.ctx.logger.log(`"${current.title}": вы ушли с формы, отклик не отправлен — откройте форму снова или пропустите вакансию`, "warn");
    await this.ctx.persist();
  }

  async skip(): Promise<void> {
    if (this.waiting === "form") {
      this.declined = true;
      return;
    }
    const current = this.takeAway();
    if (current) await this.guarded(() => this.finish(current, "declined"));
  }

  async reopen(): Promise<void> {
    const current = this.takeAway();
    if (current) await this.guarded(() => this.openForm(current));
  }

  // Вакансия, с формы которой ушли; второе нажатие её уже не получит
  private takeAway(): QueueItem | null {
    const { state } = this.ctx;
    if (this.waiting !== "away" || !state.queueRunning || !this.owns(state)) return null;
    this.setWaiting(null);
    return state.queueCurrent;
  }

  private async guarded(action: () => Promise<void>): Promise<void> {
    try {
      await action();
    } catch (e) {
      const current = this.ctx.state.queueCurrent;
      stopQueue(this.ctx, `Ошибка очереди: ${(e as Error).message}`);
      await this.ctx.persist().catch(() => {});
      if (current) await this.snapshot(current, `ошибка очереди: ${(e as Error).message}`);
    }
  }

  private async doToggle(): Promise<void> {
    const { state, panel, logger, config, captcha } = this.ctx;
    if (state.queueRunning) {
      stopQueue(this.ctx, this.owns(state) ? "Режим «из очереди» остановлен" : "Очередь в другой вкладке остановлена");
      await this.ctx.persist();
      return;
    }

    state.queueRunning = true;
    state.queueTab = this.ctx.tab.self;
    state.queueRunId = `${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
    state.queueCurrent = null;
    state.queueSubmitted = null;
    state.queueTried = [];
    state.queueRunApplied = 0;
    state.queueFailStreak = 0;
    // Старая отметка уже решённой капчи не должна остановить новый запуск; капчу на странице consumeHit увидит и потом
    captcha.consumeHit();
    panel.setQueueActive(true);
    logger.log(START_LOG[config.submitMode], config.submitMode === "dry" ? "warn" : "step");
    await this.ctx.persist();
    if (await this.serverCompatible()) await this.openNext();
  }

  // Несовместимый backend мог бы принять статусы иначе, чем думает расширение (#77): откликаться с ним нельзя.
  // Сборка без версии — только предупреждение: проверить нечем, а обновляется backend отдельно
  private async serverCompatible(): Promise<boolean> {
    const { state, backend, logger } = this.ctx;
    const version = await backend.getServerVersion();
    if (!state.queueRunning) return false;

    switch (version.state) {
      case "compatible":
        logger.log(`Сервер ${describeServer(version.server)}`, "step");
        return true;
      case "unknown":
        logger.log(UNKNOWN_VERSION_MESSAGE, "warn");
        return true;
      case "incompatible":
        stopQueue(this.ctx, incompatibleMessage(version.server));
        break;
      case "error":
        stopQueue(this.ctx, `Версия сервера недоступна: ${version.error}`);
        break;
    }
    await this.ctx.persist();
    return false;
  }

  private async doResume(): Promise<void> {
    const { state, logger, panel, captcha, pipeline, nav } = this.ctx;
    // Раньше ожидания капчи: решённая капча сама перезагружает страницу, и исход стал бы «не подтверждён» (#78)
    if (state.queueCurrent && state.queueSubmitted === state.queueCurrent.id) {
      await this.resumeSubmitted(state.queueCurrent);
      return;
    }
    await captcha.waitUntilClear();
    // Капча до начала отклика уже дождалась человека — конвейер следит только за новой
    captcha.consumeHit();
    const current = state.queueCurrent;
    if (!current) {
      await this.openNext();
      return;
    }
    if (!isPageOf(nav.url(), current.id) && !state.queueOpened) {
      // Страница загрузилась раньше перехода к текущей вакансии (её открыл hh.ru после прошлого отклика) — открыть форму
      await this.openForm(current);
      return;
    }
    if (isSignInPage(nav.url())) {
      await this.stopSignedOut(current);
      return;
    }
    // Форма этой вакансии уже открывалась и ждала человека: он ушёл с неё сам, это не сбой
    if (!isPageOf(nav.url(), current.id) && current.waiting) {
      await this.away(current);
      return;
    }
    if (!isPageOf(nav.url(), current.id) && isEmployerPage(nav.url())) {
      // Вместо формы открылась страница работодателя (#94): это про вакансию, а не сбой — очередь идёт дальше
      logger.log(`"${current.title}": отклик только на сайте работодателя — пропуск`, "warn");
      await this.finish(current, "external");
      return;
    }
    if (!isPageOf(nav.url(), current.id)) {
      // Блокировка или другой сбой: о вакансии это ничего не говорит, а следующие
      // получили бы то же самое (#75). Статус не трогаем — отклик остаётся в очереди
      stopQueue(this.ctx, `Вместо формы отклика "${current.title}" открылась страница ${new URL(nav.url()).pathname} — очередь остановлена, статус не менялся. Проверьте вход на hh.ru`);
      await this.ctx.persist();
      await this.snapshot(current, "вместо формы отклика открылась другая страница");
      return;
    }

    const vacancy = this.vacancyOf(current);
    panel.setStep(`Очередь: отклик на "${vacancy.title}"`);

    const { closed, responses } = await this.checkOnHh(current);
    if (closed) {
      // Пока шёл запрос, очередь остановили или перезапустили с другой вакансией — её не трогаем
      if (!state.queueRunning || state.queueCurrent?.id !== current.id) return;
      await this.finish(current, closed, vacancy.resume);
      return;
    }

    // В состояние уходит вместе с отметкой «Отправить» (onSubmit): страница может перезагрузиться раньше исхода (#169)
    if (state.queueCurrent?.id === current.id) state.queueCurrent.responses = responses;

    // Ждала человека до загрузки этой страницы
    const waited = current.waiting === true;
    let result: ApplyResult;
    try {
      result = await pipeline.applyOnPage(vacancy);
    } catch (e) {
      stopQueue(this.ctx, `Ошибка: ${(e as Error).message}`);
      await this.ctx.persist();
      await this.snapshot(current, `ошибка отклика: ${(e as Error).message}`);
      return;
    } finally {
      this.setWaiting(null);
    }

    // Остановку уже записал stopQueue; при перезапуске в работе другая вакансия — её не трогаем
    if (result === "stopped") return;
    // Без формы и без «Вы откликнулись»: человек открыл страницу вакансии, а не форма сломалась
    if (result === "away" || (waited && (result === "skipped" || result === "failed"))) {
      if (state.queueRunning && state.queueCurrent?.id === current.id) await this.away(current);
      return;
    }
    if (state.queueCurrent?.id === current.id) {
      // Отправлено, но само нажатие замечено не было — отклик всё равно учитывается в лимитах
      if (waited && result === "success" && state.queueSubmitted !== current.id) await markSubmitted(this.ctx);
      if (result === "declined" && state.queueSubmitted === current.id) await unmarkSubmitted(this.ctx);
    }
    if (result === "captcha") {
      // Отметка ставится до клика: по ней видно, нажата ли «Отправить»
      stopQueue(this.ctx, state.queueSubmitted === current.id ? captchaAfterSubmit(current) : "Капча посреди отклика: «Отправить» не нажата — решите капчу и запустите очередь снова");
      await this.ctx.persist();
      return;
    }
    if (result === "limit") {
      await this.stopByHhLimit(current);
      return;
    }
    if (result === "disabled") {
      stopQueue(this.ctx, 'Кнопка "Отправить" неактивна — проверьте форму вручную');
      await this.ctx.persist();
      await this.snapshot(current, "кнопка «Отправить» неактивна");
      return;
    }
    if (result === "dry_run" && this.ctx.config.submitMode === "dry")
      logger.log(`Пробный режим: "${vacancy.title}" готов к отправке`, "success");
    if (result === "outline") {
      const sent = await this.sendQuestionnaire(current);
      if (sent === "stopped") return;
      if (sent === "sent") {
        state.queueFailStreak = 0;
        await this.advance();
        return;
      }
    }
    // До finish: она уводит со страницы
    if (isQueueFailure(result) || result === "outline") await this.snapshot(current, toStatusReport(result)?.reason ?? result);
    await this.finish(current, result, vacancy.resume, responses);
  }

  private snapshot(item: QueueItem, reason: string): Promise<void> {
    return this.ctx.failures.save({ kind: "response", reason, ...failureOf(item) });
  }

  private vacancyOf(current: QueueItem): Vacancy {
    const info = extractVacancyInfo();
    return {
      ...info,
      title: current.title || info.title,
      company: current.company || info.company,
      link: this.ctx.nav.url(),
      resume: current.resume ?? undefined,
      resumeMatch: current.resumeMatch,
      letter: current.letter,
      answers: current.answers,
    };
  }

  // Слетел вход: hh.ru ведёт на регистрацию (#75). Причина — явно, в панели и в Telegram (#95); отклик остаётся в очереди
  private async stopSignedOut(current: QueueItem): Promise<void> {
    stopQueue(this.ctx, `Нет входа в hh.ru: вместо формы отклика "${current.title}" открылась страница входа — очередь остановлена, статус не менялся. Войдите в hh.ru и запустите очередь снова`);
    void this.ctx.backend.reportEvent("SignedOut", `Остановлено на "${current.title}"`);
    await this.ctx.persist();
  }

  // Единственный переход к вакансии. Перед ним — проверка, не отправит ли hh.ru отклик сам при открытии страницы (#201):
  // в пробном режиме и «нажимаю сам» такая страница не открывается никогда, а если проверить не вышло — тоже
  private async openForm(item: QueueItem): Promise<void> {
    const { state, config, logger, nav } = this.ctx;
    const mine = () => state.queueRunning && state.queueCurrent?.id === item.id;
    const probe = await this.ctx.probe.check(item.id);
    // Пока шёл запрос, очередь могли остановить или перезапустить
    if (!mine() || (await this.stoppedByCaptcha())) return;

    if (probe.state === "signin") {
      await this.stopSignedOut(item);
      return;
    }
    if (config.submitMode !== "auto" && probe.state !== "form") {
      const mode = config.submitMode === "dry" ? "Пробный режим" : "Режим «нажимаю сам»";
      if (probe.state === "captcha") {
        stopQueue(this.ctx, `${mode}: hh.ru просит капчу — очередь остановлена, "${item.title}" не открыта. Решите капчу на hh.ru и запустите очередь снова`);
        await this.ctx.persist();
        return;
      }
      if (probe.state === "quick") {
        logger.log(`${mode}: "${item.title}" не открываю — hh.ru отправил бы резюме сразу, без формы; вакансия остаётся в очереди`, "warn");
        await this.finish(item, "dry_run");
        return;
      }
      logger.log(`${mode}: "${item.title}" не открываю — не удалось узнать, не отправит ли hh.ru отклик сам (${probe.error})`, "warn");
      await this.finish(item, "unopened");
      return;
    }

    if (probe.state === "quick") {
      if (item.resumeChoice) {
        logger.log(`"${item.title}": hh.ru отправил бы отклик без формы и сам выбрал резюме — не открываю, откликнитесь вручную`, "warn");
        await this.finish(item, "quick");
        return;
      }
      // Формы не будет: архив и число откликов проверяются до открытия
      const { closed, responses } = await this.checkOnHh(item);
      if (!mine()) return;
      if (closed) {
        await this.finish(item, closed);
        return;
      }
      item.quick = true;
      item.responses = responses;
      // Режим могли сменить, пока шла проверка: страница отправила бы отклик
      if (config.submitMode !== "auto") {
        await this.finish(item, "dry_run");
        return;
      }
      logger.log(`"${item.title}": hh.ru отправляет резюме сразу, без формы — открываю, письмо приложу вдогонку`, "warn");
      state.queueCurrent = item;
      state.queueOpened = true;
      await markSubmitted(this.ctx);
      // Последняя проверка — вплотную к переходу
      if (!mine()) return;
      nav.go(responseUrl(item.id));
      return;
    }

    if (probe.state === "unknown")
      logger.log(`"${item.title}": не удалось узнать, есть ли форма отклика (${probe.error}) — открываю как обычно`, "warn");
    state.queueOpened = true;
    await this.ctx.persist();
    // Режим, смененный после проверки, открывать форму не мешает; неизвестную страницу — мешает
    if (!mine()) return;
    if (config.submitMode !== "auto" && probe.state !== "form") {
      await this.finish(item, "unopened");
      return;
    }
    nav.go(responseUrl(item.id));
  }

  // Форма архивной вакансии открывается как обычно (проверено 2026-11-10): признак — только на странице вакансии.
  // Архив закрывает только явный признак; ошибка проверки — отклик идёт как обычно.
  // Закрытая hh.ru вакансия (403 при открытой главной, #99) — тоже без «Отправить»: hh.ru ответил бы ошибкой
  // Та же страница даёт число откликов на вакансию перед своим (#148) — оно уходит в отчёт об отправке
  private async checkOnHh(item: QueueItem): Promise<{ closed: "archived" | "unavailable" | "external" | null; responses?: number }> {
    const { logger, config } = this.ctx;
    const check = await this.ctx.archive.check(item.id);
    if (check.state === "unknown") {
      logger.log(`Проверка архива "${item.title}" не удалась (${check.error}) — отклик как обычно`, "warn");
      return { closed: null };
    }
    if (check.state === "open") {
      logger.log(`"${item.title}": откликов на hh.ru — ${check.responses ?? "нет данных"}`, "step");
      return { closed: null, responses: check.responses };
    }
    const what = { archived: "вакансия в архиве", unavailable: "вакансия недоступна на hh.ru", external: "отклик только на сайте работодателя" }[check.state];
    logger.log(`"${item.title}": ${what} — «Отправить» не нажимается${config.submitMode === "dry" ? ", пробный режим: статус не отправляется" : ""}`, "warn");
    return { closed: check.state };
  }

  // «Отправить» уже нажата, и hh.ru загрузил новую страницу раньше, чем пришёл исход (#52): отклик, скорее всего, ушёл
  private async resumeSubmitted(current: QueueItem): Promise<void> {
    // Без формы hh.ru отправляет отклик уже после загрузки страницы — ждём дольше
    const result = await waitSubmitted(() => this.ctx.captcha.consumeHit(), current.quick ? QUICK_WAIT_MS : undefined);
    if (result === "limit") {
      await this.stopByHhLimit(current);
      return;
    }
    // Человек нажал «Отправить», hh.ru отклик не принял, и страницу перезагрузили (#207): форма снова ждёт его
    if (result === "unclear" && current.waiting && isPageOf(this.ctx.nav.url(), current.id) && formStillOpen(this.ctx)) {
      this.ctx.logger.log(`"${current.title}": отклик не ушёл, форма снова открыта`, "warn");
      await unmarkSubmitted(this.ctx);
      if (this.ctx.state.queueRunning && this.ctx.state.queueCurrent?.id === current.id) await this.doResume();
      return;
    }
    if (result === "captcha") {
      stopQueue(this.ctx, captchaAfterSubmit(current));
      await this.ctx.persist();
      return;
    }
    const what = current.quick ? "Отклик без формы" : "После «Отправить» загрузилась новая страница";
    this.ctx.logger.log(`${what}: "${current.title}" — ${result === "success" ? "отклик подтверждён" : "не подтверждён, проверить вручную"}`, "warn");
    if (result === "unclear") await this.snapshot(current, "«Отправить» нажата, страница сменилась, отклик не подтверждён");
    if (current.quick && result === "success") await this.ctx.pipeline.addLateLetter(this.vacancyOf(current));
    await this.finish(current, result, undefined, current.responses);
  }

  // Дневной лимит откликов hh.ru (#96): отклик не ушёл, статус не меняется — вакансия остаётся в очереди на завтра.
  // Блок ошибки с кодом лимита — свой счётчик «исчерпан», иначе после перезапуска очередь снова упрётся в отказ hh.ru.
  // Одна формулировка в тексте может быть не об этом (#168): очередь стоит, счётчик не трогаем — решает человек
  private async stopByHhLimit(current: QueueItem): Promise<void> {
    if (hhLimitSignal() === "code") {
      await this.ctx.limit.exhaust();
      stopQueue(this.ctx, `hh.ru: дневной лимит откликов исчерпан — очередь остановлена, "${current.title}" остаётся в очереди`);
      reportDailyLimit(this.ctx, `hh.ru: дневной лимит откликов исчерпан, остановлено на "${current.title}"`);
    } else {
      stopQueue(this.ctx, `hh.ru: похоже на дневной лимит откликов — очередь остановлена, "${current.title}" остаётся в очереди; свой счётчик не тронут, проверьте страницу и запустите снова`);
      reportDailyLimit(this.ctx, `hh.ru: текст о лимите откликов без кода ошибки, остановлено на "${current.title}"`);
      await this.snapshot(current, "похоже на лимит откликов, но кода ошибки нет");
    }
    await this.ctx.persist();
  }

  // Анкета без ответов (или поменялась): вопросы на сервер — LLM ответит, вакансия вернётся в очередь.
  // Уходит и в пробном режиме: это не отклик работодателю, а подготовка к нему
  private async sendQuestionnaire(item: QueueItem): Promise<"sent" | "none" | "stopped"> {
    const { logger, backend } = this.ctx;
    const questions = toServerQuestions();
    if (questions.length === 0) return "none";

    const sent = await backend.submitQuestionnaire(item.id, questions);
    if (!sent.ok) {
      stopQueue(this.ctx, `Анкета "${item.title}" не дошла до сервера: ${sent.error}`);
      await this.ctx.persist();
      return "stopped";
    }
    logger.log(`Анкета "${item.title}": ${questions.length} вопр. на сервере, вакансия вернётся в очередь с ответами LLM`, "warn");
    return "sent";
  }

  private async openNext(): Promise<void> {
    const { state, panel, logger, backend, limit, config } = this.ctx;
    if (await this.stoppedByCaptcha()) return;
    if (config.queueRunLimit > 0 && state.queueRunApplied >= config.queueRunLimit) {
      stopQueue(this.ctx, `Лимит запуска: отправлено ${state.queueRunApplied} из ${config.queueRunLimit}`);
      await this.ctx.persist();
      return;
    }
    if (await limit.isReached()) {
      stopQueue(this.ctx, `Достигнут дневной лимит (${limit.limit})`);
      reportDailyLimit(this.ctx);
      await this.ctx.persist();
      return;
    }

    const queue = await backend.getQueue();
    if (!queue.ok) {
      stopQueue(this.ctx, `Очередь недоступна: ${queue.error}`);
      await this.ctx.persist();
      return;
    }

    const next = pickNext(queue.items, state.queueTried);
    if (!next) {
      stopQueue(this.ctx, "Очередь пуста: одобренных вакансий больше нет");
      await this.ctx.persist();
      return;
    }

    // Резюме выбирает backend; на hh.ru оно находится по match профиля — тоже с сервера
    if (next.resume) {
      const resumes = await backend.getResumes();
      if (!resumes.ok) {
        stopQueue(this.ctx, `Резюме с сервера недоступны: ${resumes.error}`);
        await this.ctx.persist();
        return;
      }
      next.resumeMatch = resumes.resumes.find((r) => r.name === next.resume)?.match;
      if (!next.resumeMatch)
        logger.log(`Резюме «${next.resume}» нет на сервере — оставлю выбранное hh.ru`, "warn");
      next.resumeChoice = resumes.resumes.length > 1;
    }

    state.queueCurrent = next;
    state.queueOpened = false;
    state.queueTried.push(next.id);
    await this.ctx.persist();
    panel.setStep(`Очередь: "${next.title}"`);
    logger.log(`Очередь: открываю "${next.title}" (${next.company})`, "step");
    await pauseBetween(RANGES.nextVacancy);
    // Пока ждали, режим могли остановить кнопкой или могла появиться капча
    if (!state.queueRunning || (await this.stoppedByCaptcha())) return;
    await this.openForm(next);
  }

  // Переход увёл бы со страницы капчи, а решить её должен человек (#78): следующая вакансия не открывается, статусы не меняются
  private async stoppedByCaptcha(): Promise<boolean> {
    if (!this.ctx.captcha.consumeHit()) return false;
    stopQueue(this.ctx, "Капча: очередь остановлена, следующая вакансия не открыта — решите капчу и запустите очередь снова");
    await this.ctx.persist();
    return true;
  }

  // Сообщить исход на сервер (кроме пробного режима) и перейти к следующей вакансии.
  // Отклик, ушедший на hh.ru, сообщается всегда: очередь могли остановить или включить пробный режим, пока ждали подтверждения
  private async finish(item: QueueItem, result: ApplyResult, resume?: string, responses?: number): Promise<void> {
    const { state, logger, backend, config } = this.ctx;
    // Лимит запуска учтён в момент нажатия (onSubmit)
    const sentToHh = result === "success" || result === "unclear";
    const report = sentToHh || (state.queueRunning && config.submitMode !== "dry") ? toStatusReport(result) : null;
    if (report?.status === "Applied" && responses !== undefined) report.responses = responses;
    if (report) {
      const sent = await backend.reportStatus(item.id, report, resume ?? item.resume);
      if (!sent.ok) {
        stopQueue(this.ctx, `Статус "${item.title}" не дошёл до сервера: ${sent.error}`);
        await this.ctx.persist();
        return;
      }
      logger.log(`Сервер: "${item.title}" → ${report.status}`, report.status === "Applied" ? "success" : "warn");
    }
    // Неудачи подряд — скорее сбой на стороне hh.ru (страница блокировки на адресе формы), чем плохие вакансии (#75)
    state.queueFailStreak = isQueueFailure(result) ? state.queueFailStreak + 1 : 0;
    if (state.queueRunning && state.queueFailStreak >= QUEUE_FAIL_LIMIT) {
      stopQueue(this.ctx, `Очередь остановлена: ${state.queueFailStreak} неудачи подряд — проверьте вход на hh.ru и страницу вакансии`);
      await this.ctx.persist();
      return;
    }
    await this.advance();
  }

  private async advance(): Promise<void> {
    const { state } = this.ctx;
    state.queueCurrent = null;
    state.queueSubmitted = null;
    await this.ctx.persist();
    if (state.queueRunning)
      await this.openNext();
  }
}

const START_LOG: Record<SubmitMode, string> = {
  dry: "Очередь: пробный режим — «Отправить» не нажимается, статусы на сервер не уходят",
  manual: "Очередь: форма заполняется, «Отправить» нажимаете вы",
  auto: "Очередь: отклики отправляются",
};

// Кнопка «Откликнуться» на странице вакансии — не форма
const formStillOpen = (ctx: StepContext) => (pageOf(ctx) === "response" || qs(SELECTORS.responseModal) !== null) && submitButtonNow() !== null;

const QUICK_WAIT_MS = 15000;

const captchaAfterSubmit = (item: QueueItem) =>
  `Капча после нажатия «Отправить»: отклик на "${item.title}" мог уйти, статус не менялся — решите капчу, проверьте отклик на hh.ru и запустите очередь снова`;

// Исход на только что загруженной странице: hh.ru дорисовывает её не сразу (3 с не хватало, #110)
export async function waitSubmitted(captchaHit: () => boolean, timeoutMs = 6000): Promise<"success" | "unclear" | "captcha" | "limit"> {
  const start = Date.now();
  do {
    if (captchaHit()) return "captcha";
    if (isHhLimitReached()) return "limit";
    if (isAlreadyRespondedOnPage() || isChatAfterSubmit()) return "success";
    if (Date.now() - start >= timeoutMs) return "unclear";
    await wait(300);
  } while (true);
}
