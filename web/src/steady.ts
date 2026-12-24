// Замена содержимого без скачка: нажатый фильтр остаётся под курсором, прокрутка и фокус — на месте,
// страница не «проваливается», если нового содержимого меньше
const CONTROLS = ".tabs, .chips, .seg, .filter-select, .filters";
const TAGS = "a, button, select, input";

interface Mark { tag: string; text: string; index: number; node: Element }

// Узел после перерисовки новый: узнаём его по подписи (без чисел — счётчики меняются) и порядку среди одинаковых
const name = (node: Element) => (node.getAttribute("aria-label") ?? node.id) + (node.tagName === "INPUT" ? "" : node.textContent!.replace(/\d+/g, "").trim());
const same = (root: Element, tag: string, text: string) => [...root.querySelectorAll(tag)].filter((n) => name(n) === text);
function mark(root: Element, node: Element | null): Mark | null {
  if (!node || node === root || !root.contains(node)) return null;
  const tag = node.tagName, text = name(node);
  return { tag, text, node, index: same(root, tag, text).indexOf(node) };
}
const find = (root: Element, m: Mark | null) => (m ? same(root, m.tag, m.text)[m.index] as HTMLElement | undefined : undefined);

// Последний использованный переключатель: Safari не ставит фокус на кнопку по нажатию, поэтому одного activeElement мало
let used: Element | null = null;
const remember = (e: Event) => { used = (e.target as Element | null)?.closest?.(TAGS) ?? null; };
document.addEventListener("click", remember, true);
document.addEventListener("change", remember, true);

// Нажат переключатель вида или фильтр — страница остаётся, где была; обычная ссылка открывает раздел сверху
export const usedControl = (): boolean => !!used?.closest(`${CONTROLS}, [data-stay]`);

export function steady(root: HTMLElement, draw: () => void): void {
  const focus = mark(root, document.activeElement);
  const anchor = used?.closest(CONTROLS) ? mark(root, used) : null;
  const top = anchor?.node.getBoundingClientRect().top ?? 0;
  const before = window.scrollY;
  root.style.minHeight = "";
  draw();
  find(root, focus)?.focus({ preventScroll: true });
  const moved = find(root, anchor);
  const target = moved ? Math.max(0, moved.getBoundingClientRect().top + window.scrollY - top) : before;
  // Не хватает высоты до прежнего места — запас снизу, до следующей отрисовки
  const short = target + window.innerHeight - document.documentElement.scrollHeight;
  if (target > 0 && short > 0) root.style.minHeight = `${root.offsetHeight + short}px`;
  if (Math.abs(window.scrollY - target) >= 1) window.scrollTo(0, target);
}
