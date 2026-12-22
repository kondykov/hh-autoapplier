import { DELAYS, pause, wait } from "../core/delays";
import { normalizeText } from "../dom/query";
import { PageFailureRecorder } from "../failures/recorder";
import { ChromeStorage } from "../infra/storage";
import { ChatSource, describeWriteReason, pageFetch, type ChatHistoryMessage, type ChatState } from "./chats";
import { isChatPage, sendChatMessage, waitForInput, type SendResult } from "./reply";

// Доставка подтверждённого ответа (#48): вкладку с чатом открывает фон (background/replies.ts), страница спрашивает у него задание,
// забирает текст перед самым вводом, отправляет и сообщает итог. Без задания от фона страница ничего не пишет
export interface ReplyJob {
  chatId: number;
  // Сообщение работодателя, на которое подтверждён ответ
  messageId: number;
}

// retry — до ввода текста дело не дошло, можно попробовать ещё раз; иначе решает человек
export type ReplyOutcome = { ok: true } | { ok: false; error: string; retry?: boolean };

export type ReplyRequest =
  | { type: "hh-reply"; step: "job" }
  | { type: "hh-reply"; step: "claim" }
  | { type: "hh-reply"; step: "done"; outcome: ReplyOutcome };

// job: null — обычная вкладка; "busy" — вкладка доставки, но задание уже в работе (страница перезагрузилась): ничего не делать
export type ReplyResponse = { job: ReplyJob | "busy" | null } | { text: string } | { error: string } | { ok: true };

export const isReplyRequest = (m: unknown): m is ReplyRequest => typeof m === "object" && m !== null && (m as { type?: unknown }).type === "hh-reply";

export interface DeliveryDeps {
  url: () => string;
  chat: (chatId: number) => Promise<ChatState>;
  // Поле ввода готово; { ok: false } — писать нельзя или поле не появилось
  ready: () => Promise<SendResult & { closed?: boolean }>;
  claim: () => Promise<{ text: string } | { error: string }>;
  send: (text: string) => Promise<SendResult>;
  // Страница повела себя не так: снять её для разбора (#206)
  snapshot?: (reason: string) => Promise<void>;
}

const latest = (history: ChatHistoryMessage[]) =>
  history.reduce((last, m) => (Date.parse(m.at) > Date.parse(last.at) || (m.at === last.at && m.messageId > last.messageId) ? m : last));

// Переносы строк и пробелы hh.ru мог поправить
const sameText = (sent: string, inChat: string) => normalizeText(sent) === normalizeText(inChat);

export async function deliverReply(job: ReplyJob, d: DeliveryDeps): Promise<ReplyOutcome> {
  const broken = async (outcome: { ok: false; error: string; retry?: boolean }): Promise<ReplyOutcome> => {
    await d.snapshot?.(outcome.error);
    return outcome;
  };
  // hh.ru перенаправил — не писать в чужой чат
  if (!isChatPage(d.url(), job.chatId)) return broken({ ok: false, error: "чат не открылся", retry: true });

  let state: ChatState;
  try {
    state = await d.chat(job.chatId);
  } catch (e) {
    return { ok: false, error: `переписка не получена: ${(e as Error).message}`, retry: true };
  }
  if (!state.write.canWrite) return { ok: false, error: describeWriteReason(state.write.reason) };
  // Ответ подтверждён на конкретное сообщение: после него ничего не должно быть
  if (state.history.length === 0) return { ok: false, error: "переписка пустая: не проверить, на что отвечаем", retry: true };
  const last = latest(state.history);
  if (last.messageId !== job.messageId)
    return { ok: false, error: last.fromEmployer ? "работодатель написал ещё — синхронизируйте чаты и проверьте ответ" : "в чате уже есть ваш более новый ответ" };

  const before = new Set(state.history.map((m) => m.messageId));

  const ready = await d.ready();
  if (!ready.ok) {
    const outcome = { ok: false as const, error: ready.error, retry: !ready.closed };
    return ready.closed ? outcome : broken(outcome);
  }
  await pause(DELAYS.step);
  // Пока ждали поле, страница могла смениться
  if (!isChatPage(d.url(), job.chatId)) return broken({ ok: false, error: "чат не открылся", retry: true });

  const claimed = await d.claim();
  if ("error" in claimed) return { ok: false, error: claimed.error };
  const sent = await d.send(claimed.text);

  // Правда — в переписке: поле могло очиститься без отправки и наоборот
  for (let i = 0; i < 3; i++) {
    await wait(DELAYS.step);
    const history = await d.chat(job.chatId).then((s) => s.history, () => []);
    if (history.some((m) => !m.fromEmployer && !before.has(m.messageId) && sameText(claimed.text, m.text))) return { ok: true };
  }
  return broken({ ok: false, error: sent.ok ? "отправлено, но сообщения в чате не видно — проверьте чат hh.ru" : sent.error });
}

const ask = <T extends ReplyResponse>(request: ReplyRequest) => chrome.runtime.sendMessage<ReplyRequest, T>(request);

// true — вкладка открыта для доставки ответа: обычная работа расширения (очередь, автоответы, панель) в ней не начинается
export async function runDelivery(): Promise<boolean> {
  const { job } = await ask<{ job: ReplyJob | "busy" | null }>({ type: "hh-reply", step: "job" }).catch(() => ({ job: null }));
  if (!job) return false;
  if (job === "busy") return true;

  const chats = new ChatSource(pageFetch);
  const failures = new PageFailureRecorder(new ChromeStorage());
  const outcome = await deliverReply(job, {
    url: () => location.href,
    chat: (id) => chats.state(id),
    ready: waitForInput,
    claim: () => ask<{ text: string } | { error: string }>({ type: "hh-reply", step: "claim" }),
    send: sendChatMessage,
    snapshot: (reason) => failures.save({ kind: "chat", subject: String(job.chatId), reason }),
  }).catch((e: unknown): ReplyOutcome => ({ ok: false, error: `результат отправки неизвестен — проверьте чат hh.ru (${(e as Error).message})` }));
  await ask({ type: "hh-reply", step: "done", outcome }).catch(() => undefined);
  return true;
}
