import { DELAYS, wait } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import { setNativeValue } from "../dom/input";
import { normalizeText, qs } from "../dom/query";
import { humanClick } from "../dom/input";

export type SendResult = { ok: true } | { ok: false; error: string };

export const chatUrl = (chatId: number, origin = location.origin) => `${origin}/chat/${chatId}`;

// Открыт именно этот чат: id целиком, /chat/12 не совпадает с /chat/123
export const isChatPage = (url: string, chatId: number) =>
  new URL(url).pathname.match(/^\/chat\/(\d+)(?:\/|$)/)?.[1] === String(chatId);

async function waitFor<T>(probe: () => T | null | undefined, timeoutMs: number, stepMs = DELAYS.small): Promise<T | null> {
  const until = Date.now() + timeoutMs;
  for (;;) {
    const found = probe();
    if (found) return found;
    if (Date.now() >= until) return null;
    await wait(stepMs);
  }
}

// Поле сообщения появилось. closed — вместо него предупреждение «переписка недоступна», ждать дальше незачем
export async function waitForInput(timeoutMs: number = DELAYS.longWait): Promise<SendResult & { closed?: boolean }> {
  const found = await waitFor(() => (qs(SELECTORS.chatInput) ? "input" : qs(SELECTORS.chatWarning) ? "closed" : null), timeoutMs);
  if (found === "input") return { ok: true };
  return { ok: false, closed: found === "closed", error: normalizeText(qs(SELECTORS.chatWarning)?.textContent) || "поле сообщения не найдено" };
}

// Сообщение в открытый чат hh.ru: вставить в поле и отправить (кнопкой или Enter). Ушло — поле очистилось
export async function sendChatMessage(text: string, timeoutMs = DELAYS.longWait): Promise<SendResult> {
  const ready = await waitForInput(timeoutMs);
  if (!ready.ok) return { ok: false, error: ready.error };
  const input = qs<HTMLTextAreaElement>(SELECTORS.chatInput)!;

  input.focus();
  setNativeValue(input, text);
  // Кнопку hh.ru рисует после появления текста, не сразу
  const send = await waitFor(() => {
    const button = qs<HTMLButtonElement>(SELECTORS.chatSend);
    return button && !button.disabled ? button : null;
  }, DELAYS.short);
  if (send) await humanClick(send);
  else input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", code: "Enter", keyCode: 13, bubbles: true, cancelable: true }));

  const cleared = await waitFor(() => (qs<HTMLTextAreaElement>(SELECTORS.chatInput)?.value ?? "") === "" || undefined, DELAYS.retryNext);
  return cleared ? { ok: true } : { ok: false, error: "сообщение не ушло: поле не очистилось" };
}
