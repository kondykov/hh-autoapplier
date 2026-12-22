import type { PendingReply, ReportResult } from "../api/client";
import type { AppConfig } from "../core/config";
import type { ReplyOutcome, ReplyRequest, ReplyResponse } from "../dialogs/delivery";
import { chatUrl } from "../dialogs/reply";
import type { KeyValueStorage } from "../infra/storage";

export const REPLY_ALARM = "hh-replies";

// Одна вкладка — один ответ: дольше этого доставка не идёт, вкладка зависла или закрыта
export const JOB_TIMEOUT_MS = 3 * 60_000;

// Повтор, если до ввода текста дело не дошло (чат не открылся, нет связи с hh.ru); после последнего — ошибка в веб-интерфейсе
const RETRY_MS = [60_000, 5 * 60_000, 15 * 60_000];

const JOB = "hh_reply_job";
const ATTEMPTS = "hh_reply_attempts";

interface Job {
  tabId: number;
  chatId: number;
  messageId: number;
  startedAt: number;
  // Текст отдан странице: с этого момента повторять отправку нельзя
  claimed?: boolean;
  // Итог, который сервер ещё не принял
  report?: { sent: boolean; error?: string };
}

type Attempts = Record<string, { count: number; next: number }>;

export interface ReplyBackend {
  getPendingReplies(): Promise<PendingReply[] | null>;
  claimReply(chatId: number, messageId: number): Promise<{ text: string } | { error: string }>;
  reportReply(chatId: number, messageId: number, sent: boolean, error?: string): Promise<ReportResult>;
}

export interface ReplyTabs {
  open(url: string): Promise<number | null>;
  isOpen(id: number): Promise<boolean>;
  // Закрыть, если пользователь на неё не переключился
  close(id: number): Promise<void>;
}

const key = (r: { chatId: number; messageId: number }) => `${r.chatId}:${r.messageId}`;

// Включено настройкой; пробный режим, как и везде, не отправляет работодателю ничего
export const repliesEnabled = (c: AppConfig) => c.sendApprovedReplies && c.submitMode !== "dry" && c.server.apiKey !== "";

// Почтальон подтверждённых ответов (#48): раз в минуту спрашивает сервер и открывает чат в фоновой вкладке, по одному.
// Service worker может заснуть в любой момент — состояние в storage, все шаги строго по очереди
export class ReplyCourier {
  private queue: Promise<unknown> = Promise.resolve();

  // Вкладка открывается, а задание ещё не записано: её страница может спросить раньше
  private opening: Promise<unknown> = Promise.resolve();

  constructor(
    private storage: KeyValueStorage,
    private config: () => Promise<AppConfig>,
    private backend: ReplyBackend,
    private tabs: ReplyTabs,
    private now: () => number = Date.now,
  ) {}

  poll(): Promise<void> {
    return this.serial(async () => {
      if (await this.finishPrevious()) return;
      if (!repliesEnabled(await this.config())) return;
      const pending = await this.backend.getPendingReplies();
      if (!pending) return;

      const saved = await this.storage.get<Attempts>(ATTEMPTS, {});
      const attempts = Object.fromEntries(pending.map(key).filter((k) => k in saved).map((k) => [k, saved[k]]));
      if (Object.keys(attempts).length !== Object.keys(saved).length) await this.storage.set(ATTEMPTS, attempts);

      const next = pending.find((r) => (attempts[key(r)]?.next ?? 0) <= this.now());
      if (!next) return;
      const open = async () => {
        const tabId = await this.tabs.open(chatUrl(next.chatId, "https://hh.ru"));
        if (tabId !== null) await this.save({ tabId, chatId: next.chatId, messageId: next.messageId, startedAt: this.now() });
      };
      await (this.opening = open());
    });
  }

  async handle(request: ReplyRequest, tabId: number | undefined): Promise<ReplyResponse> {
    const ownJob = async () => {
      const job = await this.job();
      return job && job.tabId === tabId ? job : null;
    };
    // Спрашивает каждая страница чатов: ответ не ждёт очереди, где может идти запрос к серверу
    if (request.step === "job") {
      await this.opening.catch(() => undefined);
      const own = await ownJob();
      return { job: !own ? null : own.claimed || own.report ? "busy" : { chatId: own.chatId, messageId: own.messageId } };
    }
    return this.serial(async (): Promise<ReplyResponse> => {
      const own = await ownJob();
      switch (request.step) {
        case "claim": {
          if (!own || own.claimed || own.report) return { error: "ответ уже отправляется" };
          // Выключили, пока открывался чат
          if (!repliesEnabled(await this.config())) return { error: "отправка выключена в расширении или включён пробный режим" };
          // Отметка — до запроса: ответ сервера мог потеряться после того, как он отдал текст
          await this.save({ ...own, claimed: true });
          return this.backend.claimReply(own.chatId, own.messageId);
        }
        case "done":
          if (own && !own.report) await this.finish(own, request.outcome);
          return { ok: true };
      }
    });
  }

  // Идёт доставка: сбор чатов подождёт, чтобы не менять ту же запись на сервере одновременно
  busy = async (): Promise<boolean> => (await this.job()) !== null;

  // true — прежняя доставка ещё не закончена
  private async finishPrevious(): Promise<boolean> {
    const job = await this.job();
    if (!job) return false;
    if (job.report) return !(await this.deliverReport(job));
    if (this.now() - job.startedAt < JOB_TIMEOUT_MS && (await this.tabs.isOpen(job.tabId))) return true;
    await this.finish(job, job.claimed
      ? { ok: false, error: "результат отправки неизвестен — проверьте чат hh.ru" }
      : { ok: false, error: "чат не открылся", retry: true });
    return (await this.job()) !== null;
  }

  private async finish(job: Job, outcome: ReplyOutcome): Promise<void> {
    if (!outcome.ok && outcome.retry && !job.claimed && (await this.postpone(job))) await this.save(null);
    else await this.deliverReport({ ...job, report: outcome.ok ? { sent: true } : { sent: false, error: outcome.error } });
    await this.tabs.close(job.tabId);
  }

  // false — попытки кончились
  private async postpone(job: Job): Promise<boolean> {
    const attempts = await this.storage.get<Attempts>(ATTEMPTS, {});
    const count = (attempts[key(job)]?.count ?? 0) + 1;
    if (count > RETRY_MS.length) return false;
    await this.storage.set(ATTEMPTS, { ...attempts, [key(job)]: { count, next: this.now() + RETRY_MS[count - 1] } });
    return true;
  }

  private async deliverReport(job: Job): Promise<boolean> {
    // Сначала записать: сервер недоступен — итог уйдёт со следующим опросом
    await this.save(job);
    const { ok } = await this.backend.reportReply(job.chatId, job.messageId, job.report!.sent, job.report!.error);
    if (ok) await this.save(null);
    return ok;
  }

  private job = () => this.storage.get<Job | null>(JOB, null);

  private save = (job: Job | null) => this.storage.set(JOB, job);

  private serial<T>(work: () => Promise<T>): Promise<T> {
    const result = this.queue.then(work);
    this.queue = result.catch(() => undefined);
    return result;
  }
}
