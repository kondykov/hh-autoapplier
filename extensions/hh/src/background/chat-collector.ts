import type { DialogsResult, StatsResult } from "../api/client";
import type { AppConfig } from "../core/config";
import { DELAYS, jitter, pause } from "../core/delays";
import type { KeyValueStorage } from "../infra/storage";
import { CHATIK, ChatSource, MAX_HISTORIES, needsHistory, type DialogChat, type JsonFetch } from "../dialogs/chats";

// Как часто собирать чаты без кнопки (±30%): новая нагрузка на hh.ru, поэтому редко
export const COLLECT_MS = 30 * 60_000;

// hh.ru ответил, а сервер чаты не принял: повторить раньше
const SERVER_RETRY_MS = 5 * 60_000;

const DAY = 24 * 3600_000;

const NEXT = "hh_chat_collect_next";
const SEEN = "hh_chat_collect_seen";
export const COLLECT_STATUS = "hh_chat_collect_status";

// Последний автосбор — для страницы настроек. since — с какого времени чаты уже на сервере
export interface CollectStatus {
  at: number;
  since?: number;
  newMessages?: number;
  error?: string;
}

export interface CollectBackend {
  getStats(quiet?: boolean): Promise<StatsResult>;
  importDialogs(chats: DialogChat[], quiet?: boolean): Promise<DialogsResult>;
}

type Chats = Pick<ChatSource, "recent" | "history">;

// Новые сообщения работодателей — на сервер без кнопки (#48, решение владельца 2026-12-22). Только чтение: GET не помечает прочитанным.
// «Спасибо» на отказы отсюда не отправляется: оно ждёт кнопки «Синхронизировать чаты»
export class ChatCollector {
  private running = false;

  constructor(
    private storage: KeyValueStorage,
    private config: () => Promise<AppConfig>,
    private backend: CollectBackend,
    private chats: () => Chats,
    private now: () => number = Date.now,
  ) {}

  async tick(): Promise<void> {
    if (this.running) return;
    this.running = true;
    try {
      const config = await this.config();
      if (!config.autoChatSync || !config.server.apiKey) return;
      if (this.now() < (await this.storage.get(NEXT, 0))) return;
      // Сервер недоступен — hh.ru не трогаем, спросим через минуту
      if (!(await this.backend.getStats(true)).ok) return;
      // Записать до запросов: service worker могут остановить посреди сбора
      await this.storage.set(NEXT, this.now() + jitter(COLLECT_MS));
      await this.collect();
    } finally {
      this.running = false;
    }
  }

  private async collect(): Promise<void> {
    const at = this.now();
    const { since } = await this.storage.get<Partial<CollectStatus>>(COLLECT_STATUS, {});
    const fail = (error: string) => this.storage.set<CollectStatus>(COLLECT_STATUS, { at, since, error });

    const source = this.chats();
    let chats: DialogChat[];
    try {
      // С прошлого сбора с запасом в час; первый раз — как по кнопке
      chats = await source.recent(3, since === undefined ? 30 : Math.min(30, (at - since) / DAY + 1 / 24), at);
    } catch (e) {
      return fail(`чаты hh.ru не получены: ${(e as Error).message}`);
    }

    // Переписку, которая уже на сервере, второй раз не спрашиваем
    const seen = await this.storage.get<Record<string, number>>(SEEN, {});
    const fresh = chats.filter((c) => needsHistory(c) && seen[c.chatId] !== c.messageId).slice(0, MAX_HISTORIES);
    for (const chat of fresh) {
      try {
        await pause(DELAYS.click);
        chat.history = await source.history(chat.chatId);
      } catch {
        // Не помеха: на сервер уйдёт последнее сообщение
        break;
      }
    }

    let newMessages = 0;
    if (chats.length > 0) {
      const res = await this.backend.importDialogs(chats, true);
      if (!res.ok) {
        await this.storage.set(NEXT, this.now() + SERVER_RETRY_MS);
        return fail(`чаты не приняты сервером: ${res.error}`);
      }
      newMessages = res.result.newMessages;
    }
    await this.storage.set(SEEN, Object.fromEntries(chats.filter((c) => c.history || seen[c.chatId] === c.messageId).map((c) => [c.chatId, c.messageId])));
    await this.storage.set<CollectStatus>(COLLECT_STATUS, { at, since: at, newMessages });
  }
}

export interface ChatFetchRequest {
  type: "hh-chat-fetch";
  url: string;
}

// Страница hh.ru выполняет для фона только чтение API чатов
export const isChatFetchRequest = (m: unknown): m is ChatFetchRequest =>
  typeof m === "object" && m !== null && (m as ChatFetchRequest).type === "hh-chat-fetch"
  && typeof (m as ChatFetchRequest).url === "string" && (m as ChatFetchRequest).url.startsWith(`${CHATIK}/`);

// Запрос из фона; hh.ru его не принял — через открытую вкладку hh.ru, как при ручной синхронизации
export const withPageFallback = (direct: JsonFetch, page: JsonFetch): JsonFetch => async (url) => {
  try {
    return await direct(url);
  } catch (e) {
    return page(url).catch(() => { throw e; });
  }
};
