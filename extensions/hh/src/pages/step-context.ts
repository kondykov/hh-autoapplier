import type { BackendClient } from "../api/client";
import type { ArchiveChecker } from "../apply/archive-check";
import type { ApplyPipeline } from "../apply/pipeline";
import type { ResponseProber } from "../apply/response-probe";
import type { CaptchaGuard } from "../captcha/guard";
import type { AppConfig } from "../core/config";
import type { DailyLimit } from "../core/daily-limit";
import type { AppState } from "../core/state";
import type { FailureRecorder } from "../failures/recorder";
import { detectPageType, type PageType } from "../dom/page-type";
import type { KeyValueStorage } from "../infra/storage";
import type { Logger } from "../infra/logger";
import type { TabInfo } from "../infra/tab";
import type { QueueItem } from "../queue/queue-mode";
import type { PanelStore } from "../shared/panel/store";

// Переходы между страницами hh.ru; в тестах подменяется, чтобы шаги не трогали window.location
export interface Navigator {
  url(): string;
  go(url: string): void;
}

export const browserNavigator: Navigator = {
  url: () => location.href,
  go: (url) => {
    location.href = url;
  },
};

// То, что шагам нужно от панели; полное состояние панели — shared/panel/store.ts
export type StepPanel = Pick<PanelStore, "setStep" | "setQueueActive" | "setQueueWaiting" | "setRejectActive">;

// Общее для всех шагов: состояние, настройки, панель, конвейер отклика и служебные действия
export interface StepContext {
  state: AppState;
  config: AppConfig;
  storage: KeyValueStorage;
  panel: StepPanel;
  logger: Logger;
  limit: DailyLimit;
  backend: Pick<BackendClient, "getServerVersion" | "getQueue" |"getResumes" | "reportStatus" | "submitQuestionnaire" | "reportEvent" | "importVacancies" | "importDialogs" | "reportAutoReply">;
  pipeline: Pick<ApplyPipeline, "applyOnPage" | "addLateLetter">;
  // Вакансия в архиве: форма этого не показывает (#70)
  archive: ArchiveChecker;
  // Не отправит ли hh.ru отклик сам при открытии страницы (#201)
  probe: ResponseProber;
  captcha: Pick<CaptchaGuard, "waitUntilClear" | "consumeHit">;
  nav: Navigator;
  // Своя вкладка: очередь ведёт только вкладка-владелец (#51)
  tab: TabInfo;
  // Снимок страницы при сбое (#206)
  failures: FailureRecorder;
  // Сохранить состояние и обновить счётчики панели
  persist(): Promise<void>;
}

export const pageOf = (ctx: StepContext): PageType => detectPageType(ctx.nav.url());

// Дневной лимит — владельцу в Telegram (#28). Ответ не ждём: сервер шлёт одно сообщение в сутки, без сервера запрос просто не дойдёт
export function reportDailyLimit(ctx: StepContext, details = `Лимит: ${ctx.limit.limit} откликов в день`): void {
  void ctx.backend.reportEvent("DailyLimit", details);
}

// Чей это снимок и что вырезать из журнала
export const failureOf = (item: QueueItem) => ({ subject: item.id, personal: [item.title, item.company, item.resume, item.resumeMatch] });

export function stopQueue(ctx: StepContext, message: string): void {
  ctx.state.queueRunning = false;
  ctx.state.queueCurrent = null;
  ctx.state.queueSubmitted = null;
  ctx.panel.setQueueActive(false);
  ctx.panel.setStep(message);
  ctx.logger.log(message, "warn");
}

// Отклик сейчас уйдёт (#52): отметка и лимиты — до клика или перехода, после них hh.ru может сразу загрузить новую страницу
export async function markSubmitted(ctx: Pick<StepContext, "state" | "limit" | "persist" | "failures">): Promise<void> {
  ctx.state.queueSubmitted = ctx.state.queueCurrent?.id ?? null;
  ctx.state.queueRunApplied++;
  await ctx.limit.increment();
  await ctx.persist();
  const current = ctx.state.queueCurrent;
  if (current) await ctx.failures.keepSteps(failureOf(current));
}

// Отмеченный отклик не ушёл (#207): hh.ru оставил форму открытой
export async function unmarkSubmitted(ctx: Pick<StepContext, "state" | "limit" | "persist">): Promise<void> {
  ctx.state.queueSubmitted = null;
  ctx.state.queueRunApplied = Math.max(0, ctx.state.queueRunApplied - 1);
  await ctx.limit.decrement();
  await ctx.persist();
}

// Шаг страницы: продолжает работу после загрузки страницы, если его режим включён
export interface PageStep {
  readonly name: string;
  // Шаг берётся за эту страницу в текущем состоянии
  accepts(page: PageType, state: AppState): boolean;
  resume(): Promise<void>;
}

// Первый подходящий шаг
export const pickStep = (steps: PageStep[], page: PageType, state: AppState): PageStep | null =>
  steps.find((s) => s.accepts(page, state)) ?? null;
