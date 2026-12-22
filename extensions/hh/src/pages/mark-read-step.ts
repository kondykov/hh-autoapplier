import { DELAYS, pause, pauseBetween, RANGES } from "../core/delays";
import { ChatSource, pageFetch } from "../dialogs/chats";
import { chatUrl, isChatPage, waitForInput } from "../dialogs/reply";
import type { StepContext } from "./step-context";

// Чатов за одно нажатие
export const MARK_READ_LIMIT = 20;

// Столько чатов не открылось — дальше не идём
const FAIL_LIMIT = 3;

// Работа живёт между загрузками страниц; старше — вкладку закрыли или бросили, не продолжать
export const MARK_READ_TTL_MS = 30 * 60_000;

const KEY = "hh_mark_read";

interface Job {
  id: string;
  tab: number | null;
  at: number;
  // Ещё не открытые чаты: первый — тот, что открывается сейчас
  left: number[];
  opened: number[];
  failed: number;
  // Непрочитанных отказов больше, чем взято за это нажатие
  more: boolean;
}

export type RejectionReader = Pick<ChatSource, "unreadRejections">;

// «Отметить отказы прочитанными» (#224): прочитанным чат делает сам hh.ru, когда он открыт. Поэтому непрочитанные чаты,
// где отказ поставил hh.ru (DISCARD), открываются по одному, каждый — отдельной загрузкой страницы. Работодателю ничего не пишется
export class MarkReadStep {
  constructor(
    private ctx: StepContext,
    private chats: RejectionReader = new ChatSource(pageFetch, () => pause(DELAYS.click)),
    private ready: () => Promise<{ ok: boolean; closed?: boolean }> = waitForInput,
    private now: () => number = Date.now,
  ) {}

  private starting = false;

  async toggle(): Promise<void> {
    if (this.starting) return;
    if (await this.own()) return this.stop();
    this.starting = true;
    try {
      await this.start();
    } finally {
      this.starting = false;
    }
  }

  private async start(): Promise<void> {
    const { state, logger, panel, tab } = this.ctx;
    if (state.queueRunning) return logger.log("Идёт очередь: сначала остановите её, потом отмечайте отказы", "error");
    if (state.autoReplies.length > 0) return logger.log("Идут ответы на отказы: дождитесь их окончания", "error");
    const other = await this.job();
    if (other && other.tab !== null && (await tab.isOpen(other.tab)))
      return logger.log("Отказы уже отмечаются в другой вкладке", "error");

    panel.setStep("Ищу непрочитанные отказы…");
    let found: number[];
    try {
      found = await this.chats.unreadRejections(MARK_READ_LIMIT + 1);
    } catch (e) {
      logger.log(`Чаты hh.ru не получены: ${(e as Error).message}`, "error");
      panel.setStep("Отказы не отмечены: ошибка — см. журнал");
      return;
    }
    if (found.length === 0) {
      panel.setStep("Непрочитанных отказов нет");
      return;
    }
    const left = found.slice(0, MARK_READ_LIMIT);
    const job: Job = { id: crypto.randomUUID(), tab: tab.self, at: this.now(), left, opened: [], failed: 0, more: found.length > left.length };
    await this.save(job);
    this.show(job);
    logger.log(`Отмечаю отказы прочитанными: ${left.length}`, "step");
    this.open(left[0]);
  }

  // Остановить: и кнопкой, и когда вкладку занимает другая работа
  async stop(message = "Отметка отказов остановлена"): Promise<void> {
    const job = await this.own();
    if (!job) return;
    await this.save(null);
    this.ctx.panel.setMarkingRead(null);
    this.ctx.panel.setStep(`${message}, открыто чатов: ${job.opened.length}`);
    this.ctx.logger.log(`${message}, открыто чатов: ${job.opened.length}`, "warn");
  }

  // После загрузки страницы. false — работы нет, страница свободна
  async resume(): Promise<boolean> {
    const { state, panel, captcha, nav, logger } = this.ctx;
    let job = await this.own();
    if (!job) return false;
    if (state.queueRunning) {
      await this.stop("Запущена очередь: отметка отказов прервана");
      return false;
    }
    const chatId = job.left[0];
    if (!isChatPage(nav.url(), chatId)) {
      // hh.ru увёл на страницу капчи: после неё он сам вернёт в чат. Иначе человек ушёл со страницы — не мешать ему
      if (captcha.consumeHit()) {
        this.show(job);
        return true;
      }
      await this.stop("Чат не открыт: отметка отказов прервана");
      return false;
    }
    this.show(job);

    let ready = await this.ready();
    if (await captcha.waitUntilClear()) ready = await this.ready();
    // Поле ввода или «переписка недоступна» — чат показан
    const shown = ready.ok || !!ready.closed;
    if (!shown) logger.log(`Чат ${chatId} не открылся`, "warn");

    // Остановили, пока чат открывался
    if (!(await this.same(job))) return true;
    job = {
      ...job, at: this.now(), left: job.left.slice(1),
      opened: shown ? [...job.opened, chatId] : job.opened, failed: job.failed + (shown ? 0 : 1),
    };
    await this.save(job);
    this.show(job);
    if (job.failed >= FAIL_LIMIT) {
      await this.stop("Чаты не открываются: отметка отказов прервана");
      return true;
    }

    await pauseBetween(RANGES.nextVacancy);
    await captcha.waitUntilClear();
    if (!(await this.same(job))) return true;
    if (state.queueRunning) {
      await this.stop("Запущена очередь: отметка отказов прервана");
      return true;
    }
    if (job.left.length > 0) {
      await this.save({ ...job, at: this.now() });
      this.open(job.left[0]);
      return true;
    }
    await this.save(null);
    await this.report(job);
    panel.setMarkingRead(null);
    return true;
  }

  // Верить не открытию, а hh.ru: перечитать непрочитанные
  private async report(job: Job): Promise<void> {
    const { panel, logger } = this.ctx;
    const more = job.more ? ". Отказы ещё есть — нажмите кнопку снова" : "";
    let text: string;
    let done = false;
    try {
      const unread = new Set(await this.chats.unreadRejections(Infinity));
      const read = job.opened.filter((id) => !unread.has(id)).length;
      done = read === job.opened.length && job.failed === 0;
      text = `Прочитано отказов: ${read} из ${job.opened.length + job.failed}${more}`;
    } catch (e) {
      text = `Открыто чатов с отказами: ${job.opened.length}. Стали ли они прочитанными, узнать не вышло (${(e as Error).message})${more}`;
    }
    panel.setStep(text);
    logger.log(text, done ? "success" : "warn");
  }

  private open(chatId: number): void {
    this.ctx.nav.go(chatUrl(chatId, new URL(this.ctx.nav.url()).origin));
  }

  private show(job: Job): void {
    const done = job.opened.length + job.failed;
    this.ctx.panel.setMarkingRead({ done, total: done + job.left.length });
    this.ctx.panel.setStep("Отмечаю отказы прочитанными: чаты открываются по одному в этой вкладке");
  }

  private async job(): Promise<Job | null> {
    const job = await this.ctx.storage.get<Job | null>(KEY, null);
    return job && this.now() - job.at <= MARK_READ_TTL_MS ? job : null;
  }

  private async own(): Promise<Job | null> {
    const job = await this.job();
    return job && job.tab === this.ctx.tab.self ? job : null;
  }

  private same = async (job: Job): Promise<boolean> => (await this.own())?.id === job.id;

  private save = (job: Job | null) => this.ctx.storage.set(KEY, job);
}
