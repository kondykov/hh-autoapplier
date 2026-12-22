import { DELAYS, pause } from "../core/delays";
import { ChatSource, pageFetch, type DialogChat } from "../dialogs/chats";
import { openNextRejection } from "../rejects/runner";
import type { StepContext } from "./step-context";

// Чаты с работодателями: открыть следующий отказ, по кнопке — подряд, пока отказы не кончатся
export class RejectStep {
  private running = false;

  constructor(
    private ctx: StepContext,
    private source: Pick<ChatSource, "recent"> = new ChatSource(pageFetch, () => pause(DELAYS.click)),
  ) {}

  async next(chats?: DialogChat[]): Promise<boolean> {
    const { logger, panel, nav } = this.ctx;
    const url = nav.url();
    if (!url.includes("/chat") && !url.includes("/applicant/negotiations")) {
      logger.log("Откройте страницу чатов (/chat или /applicant/negotiations)", "error");
      return false;
    }

    const found = await openNextRejection(logger, chats ?? (await this.loadChats()));
    if (!found)
      panel.setStep("Отказов больше нет");
    return found;
  }

  // Состояние откликов от hh.ru точнее текста (#204); запрос не помечает чаты прочитанными. Не вышло — решает текст
  private async loadChats(): Promise<DialogChat[]> {
    try {
      return await this.source.recent();
    } catch (e) {
      this.ctx.logger.log(`Состояние откликов не получено (${(e as Error).message}) — отказы ищу по тексту`, "warn");
      return [];
    }
  }

  async toggleAuto(): Promise<void> {
    this.running = !this.running;
    this.ctx.panel.setRejectActive(this.running);
    const chats = this.running ? await this.loadChats() : [];
    while (this.running) {
      if (!(await this.next(chats)))
        this.running = false;
    }
    this.ctx.panel.setRejectActive(false);
  }
}
