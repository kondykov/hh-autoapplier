import { DELAYS, pause } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import { normalizeText, qs, qsa } from "../dom/query";
import type { Logger } from "../infra/logger";
import type { DialogChat } from "../dialogs/chats";
import { isRejection } from "./matcher";
import { humanClick } from "../dom/input";

const processed = new Set<string>();

// Перерисовка списка заменяет DOM-элементы, а чат остаётся тем же: ключ — ссылка на чат, без неё — текст значка
const chatKey = (badge: Element) =>
  badge.closest(SELECTORS.chatLink)?.getAttribute("href")?.split("?")[0] ?? normalizeText(badge.textContent);

export async function enableUnreadFilter(): Promise<void> {
  const filter = qs<HTMLElement>(SELECTORS.chatUnreadFilter);
  // У чекбокса hh.ru нет aria-checked: по одному атрибуту клик шёл бы каждый раз и выключал фильтр (#181)
  const on = filter instanceof HTMLInputElement ? filter.checked : filter?.getAttribute("aria-checked") === "true";
  if (filter && !on) await humanClick(filter);
}

const chatId = (badge: Element) => chatKey(badge).match(/\/chat\/(\d+)/)?.[1];

// Последнее сообщение и состояние отклика — из списка чатов hh.ru, если чат там нашёлся; иначе только текст значка.
// Последним писал соискатель — ждать ответа не от чего, открывать нечего
function isRejectionChat(badge: Element, chats: DialogChat[]): boolean {
  const id = chatId(badge);
  const chat = id ? chats.find((c) => String(c.chatId) === id) : undefined;
  if (!chat) return isRejection(badge.textContent ?? "");
  return chat.fromEmployer && isRejection(`${chat.text} ${badge.textContent ?? ""}`, chat.state);
}

// Открывает по одному ещё необработанный чат с отказом; возвращает false, если таких не осталось
export async function openNextRejection(logger: Logger, chats: DialogChat[] = []): Promise<boolean> {
  await enableUnreadFilter();
  const badge = qsa<HTMLElement>(SELECTORS.chatUnreadBadge).find(
    (b) => !processed.has(chatKey(b)) && isRejectionChat(b, chats),
  );
  if (!badge) return false;
  processed.add(chatKey(badge));
  badge.scrollIntoView?.({ block: "center" });
  await humanClick(badge);
  logger.log(`Отказ открыт: "${(badge.textContent ?? "").trim().slice(0, 60)}"`, "step");
  await pause(DELAYS.step);
  return true;
}
