// Чаты откликов hh.ru через API страницы «Чаты» (chatik.hh.ru, проверено вживую 2026-10-26).
// Только GET: список и данные чата не помечают сообщения прочитанными (это делает отдельный POST при открытии чата)
export const CHATIK = "https://chatik.hh.ru/chatik/api";

// Чат для POST /api/dialogs: последнее сообщение и состояние отклика
export interface DialogChat {
  chatId: number;
  vacancyId: string | null;
  title: string;
  company: string;
  // applicantState: DISCARD, INVITATION, INTERVIEW, RESPONSE…; null — не сообщено
  state: string | null;
  messageId: number;
  text: string;
  at: string;
  fromEmployer: boolean;
  // Переписка чата от старых к новым (#187); нет — не запрашивалась или не получена
  history?: ChatHistoryMessage[];
}

export interface ChatHistoryMessage {
  messageId: number;
  text: string;
  at: string;
  fromEmployer: boolean;
}

export interface ChatsPage {
  chats: DialogChat[];
  // Чаты этой страницы с непрочитанными сообщениями
  unread: number[];
  // Участник-соискатель: нужен для chat_data
  applicantId: string | null;
  nextFrom: string | null;
  // Самое старое событие страницы (мс): по нему сбор останавливается
  oldest: number | null;
}

export interface WritePossibility {
  canWrite: boolean;
  // Почему нельзя: WITHOUT_INVITATION, DISABLED_BY_EMPLOYER…
  reason: string | null;
}

export interface ChatState {
  write: WritePossibility;
  history: ChatHistoryMessage[];
}

interface RawMessage {
  id?: number;
  creationTime?: string;
  text?: string;
  participantId?: string;
  // SIMPLE, WIDGET, ADDRESS…; служебные — SYSTEM, PARTICIPANT_JOINED, PARTICIPANT_LEFT
  type?: string;
  hidden?: boolean;
  workflowTransition?: { applicantState?: string | null } | null;
}

interface RawChat {
  id?: number;
  type?: string;
  unreadCount?: number;
  resources?: { VACANCY?: string[] };
  currentParticipantId?: string;
  lastMessage?: RawMessage | null;
  lastActivityTime?: string;
}

interface RawChats {
  chats?: { items?: RawChat[]; nextFrom?: string | null };
  chatsDisplayInfo?: Record<string, { title?: string; subtitle?: string }>;
}

export function parseChats(json: unknown): ChatsPage {
  const raw = (json ?? {}) as RawChats;
  const items = raw.chats?.items ?? [];
  const display = raw.chatsDisplayInfo ?? {};
  const chats: DialogChat[] = [];
  for (const item of items) {
    const message = item.lastMessage;
    if (typeof item.id !== "number" || item.type !== "NEGOTIATION" || !message || typeof message.id !== "number") continue;
    const info = display[String(item.id)] ?? {};
    chats.push({
      chatId: item.id,
      vacancyId: item.resources?.VACANCY?.[0] ?? null,
      title: info.title ?? "",
      company: info.subtitle ?? "",
      state: message.workflowTransition?.applicantState ?? null,
      messageId: message.id,
      text: message.text ?? "",
      at: message.creationTime ?? item.lastActivityTime ?? new Date(0).toISOString(),
      fromEmployer: message.participantId !== item.currentParticipantId,
    });
  }
  // Время со смещением (+03:00): сравнивать числами, не строками
  const times = items.map((i) => Date.parse(i.lastActivityTime ?? i.lastMessage?.creationTime ?? "")).filter((t) => !Number.isNaN(t));
  return {
    chats,
    unread: items.flatMap((i) => (typeof i.id === "number" && (i.unreadCount ?? 0) > 0 ? [i.id] : [])),
    applicantId: items.find((i) => i.currentParticipantId)?.currentParticipantId ?? null,
    nextFrom: raw.chats?.nextFrom ?? null,
    oldest: times.length ? Math.min(...times) : null,
  };
}

export function parseWritePossibility(json: unknown): WritePossibility {
  const wp = (json as { chat?: { writePossibility?: { name?: string; writeDisabledReasons?: string[] } } } | null)?.chat?.writePossibility;
  const name = wp?.name ?? "";
  if (name.startsWith("ENABLED")) return { canWrite: true, reason: null };
  return { canWrite: false, reason: wp?.writeDisabledReasons?.[0] ?? (name || "нет данных о переписке") };
}

// Сервер хранит столько же (EmployerMessage.MaxText)
const MAX_HISTORY_TEXT = 4000;

const SERVICE_MESSAGES = new Set(["SYSTEM", "PARTICIPANT_JOINED", "PARTICIPANT_LEFT"]);

// Сообщения из chat_data (проверено вживую 2026-12-22): отдельного запроса переписки у hh.ru нет, в ответе — последние 20.
// Автор — по participantId: сообщения бота работодателя тоже от работодателя
export function parseHistory(json: unknown): ChatHistoryMessage[] {
  const chat = (json as { chat?: { currentParticipantId?: string; messages?: { items?: RawMessage[] } } } | null)?.chat;
  const me = chat?.currentParticipantId;
  // Без своего id не отличить свои сообщения от чужих
  if (!me) return [];
  return (chat.messages?.items ?? []).flatMap((m) =>
    typeof m.id === "number" && m.creationTime && m.text?.trim() && !m.hidden && !SERVICE_MESSAGES.has(m.type ?? "")
      ? [{ messageId: m.id, text: m.text.slice(0, MAX_HISTORY_TEXT), at: m.creationTime, fromEmployer: m.participantId !== me }]
      : []);
}

const REASONS: Record<string, string> = {
  WITHOUT_INVITATION: "работодатель отклонил отклик — переписка только после приглашения",
  DISABLED_BY_EMPLOYER: "работодатель закрыл переписку",
};

export const describeWriteReason = (reason: string | null): string => (reason && REASONS[reason]) || reason || "писать нельзя";

// Переписка запрашивается отдельно для каждого чата: не больше стольких за синхронизацию, начиная с новых
export const MAX_HISTORIES = 20;

// Нужна для черновика ответа (#187): последним написал работодатель и это не отказ
export const needsHistory = (chat: DialogChat) => chat.fromEmployer && chat.state !== "DISCARD";

export type JsonFetch = (url: string) => Promise<unknown>;

// В расширении — fetch со страницы hh.ru с её cookie
export const pageFetch: JsonFetch = async (url) => {
  const res = await fetch(url, { credentials: "include", headers: { Accept: "application/json" } });
  if (!res.ok) throw new Error(`hh.ru ответил ${res.status}`);
  return res.json();
};

export class ChatSource {
  private applicantId: string | null = null;

  constructor(
    private get: JsonFetch = pageFetch,
    private pause: () => Promise<void> = async () => {},
  ) {}

  // Непрочитанные чаты, где отказ поставил сам hh.ru, от новых к старым: не больше limit и maxPages страниц по 20
  async unreadRejections(limit: number, maxPages = 10): Promise<number[]> {
    const found = new Set<number>();
    let from: string | null = null;
    for (let i = 0; i < maxPages; i++) {
      const page = await this.page(from);
      for (const c of page.chats)
        if (c.state === "DISCARD" && c.fromEmployer && page.unread.includes(c.chatId)) found.add(c.chatId);
      from = page.nextFrom;
      if (!from || found.size >= limit) break;
      await this.pause();
    }
    return [...found].slice(0, limit);
  }

  // Последние чаты: не больше maxPages страниц по 20 и не старше maxAgeDays
  async recent(maxPages = 3, maxAgeDays = 30, now = Date.now()): Promise<DialogChat[]> {
    const since = now - maxAgeDays * 24 * 3600 * 1000;
    const result: DialogChat[] = [];
    let from: string | null = null;
    for (let i = 0; i < maxPages; i++) {
      const page = await this.page(from);
      this.applicantId ??= page.applicantId;
      result.push(...page.chats.filter((c) => Date.parse(c.at) >= since));
      from = page.nextFrom;
      if (!from || (page.oldest && page.oldest < since)) break;
      await this.pause();
    }
    return result;
  }

  private async page(from: string | null): Promise<ChatsPage> {
    return parseChats(await this.get(`${CHATIK}/chats?do_not_track_session_events=true${from ? `&from=${encodeURIComponent(from)}` : ""}`));
  }

  async writePossibility(chatId: number): Promise<WritePossibility> {
    return parseWritePossibility(await this.chatData(chatId));
  }

  // Последние сообщения чата; GET не помечает их прочитанными
  async history(chatId: number): Promise<ChatHistoryMessage[]> {
    return parseHistory(await this.chatData(chatId));
  }

  // Можно ли писать и последние сообщения — перед отправкой ответа и после неё (#48). Вкладка новая: id соискателя — из списка чатов
  async state(chatId: number): Promise<ChatState> {
    this.applicantId ??= parseChats(await this.get(`${CHATIK}/chats?do_not_track_session_events=true`)).applicantId;
    const data = await this.chatData(chatId);
    return { write: parseWritePossibility(data), history: parseHistory(data) };
  }

  private chatData(chatId: number): Promise<unknown> {
    const applicant = this.applicantId ? `&applicantId=${encodeURIComponent(this.applicantId)}` : "";
    return this.get(`${CHATIK}/chat_data?chatId=${chatId}${applicant}&do_not_track_session_events=true`);
  }
}
