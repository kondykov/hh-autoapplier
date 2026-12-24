// Клавиши «Писем» (#128): J/K — следующая/предыдущая карточка, A — одобрить, X (и прежняя R) — отклонить, E — к письму.
// Клавиша — по физической кнопке (code), поэтому работает и в русской раскладке. Не срабатывают в полях ввода,
// с Ctrl/Alt/Cmd и при открытом диалоге
export type ReviewKey = "next" | "prev" | "approve" | "decline" | "letter";

const CODES: Record<string, ReviewKey> = { KeyJ: "next", KeyK: "prev", KeyA: "approve", KeyX: "decline", KeyR: "decline", KeyE: "letter" };

export const REVIEW_KEY_HINTS: [string, string][] = [["J/K", "по очереди"], ["A", "одобрить"], ["X", "отклонить"], ["E", "письмо"]];

// Фокус в поле: набор текста, а не команда
export function isTyping(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  return target.isContentEditable || target.tagName === "INPUT" || target.tagName === "TEXTAREA" || target.tagName === "SELECT";
}

export function reviewKey(e: Pick<KeyboardEvent, "code" | "ctrlKey" | "metaKey" | "altKey" | "target">): ReviewKey | null {
  if (e.ctrlKey || e.metaKey || e.altKey || isTyping(e.target)) return null;
  if (document.querySelector(".dialog-backdrop")) return null;
  return CODES[e.code] ?? null;
}

export interface ReviewCards {
  // Узел раздела: снят со страницы — клавиши больше не нужны
  root: HTMLElement;
  cards: () => HTMLElement[];
  // Выбранная карточка; null — ещё не выбирали: A и R тогда не решают, а только выбирают первую
  current: () => HTMLElement | null;
  select: (card: HTMLElement) => void;
  // После решения — к следующей нерешённой
  next: (card: HTMLElement) => void;
}

// Кнопки и поле карточки — по data-key: "approve", "decline", "letter"
export function bindReviewKeys({ root, cards, current, select, next }: ReviewCards): void {
  const move = (step: number) => {
    const all = cards();
    const now = current();
    const card = now ? all[all.indexOf(now) + step] : all[0];
    if (card) select(card);
  };

  const onKey = (e: KeyboardEvent) => {
    if (!root.isConnected) { document.removeEventListener("keydown", onKey); return; }
    const key = reviewKey(e);
    if (!key) return;
    e.preventDefault();
    if (key === "next") return move(1);
    if (key === "prev") return move(-1);
    const card = current();
    if (!card) return move(1);
    if (key === "letter") return card.querySelector<HTMLElement>("[data-key=letter]")?.focus();
    const button = card.querySelector<HTMLButtonElement>(`[data-key=${key}]`);
    if (!button || button.disabled) return;
    button.click();
    next(card);
  };
  document.addEventListener("keydown", onKey);
}
