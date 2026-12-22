import { SELECTORS } from "../core/selectors";
import { maskAll, maskStrict, maskText, maskToken, maskUrl } from "./mask";

// Разметка страницы без личных данных (#206): теги, служебные атрибуты и слова интерфейса. Скрипты, картинки, адреса и значения полей не попадают

export const MAX_MARKUP = 300_000;

// Одинаковых соседей (вакансии, чаты, сообщения) для разбора хватает нескольких
const MAX_SAME = 8;

const DROP = new Set(["SCRIPT", "STYLE", "TEMPLATE", "NOSCRIPT", "LINK", "META", "OBJECT", "EMBED", "BASE"]);
const EMPTY = new Set(["SVG", "CANVAS", "VIDEO", "AUDIO", "PICTURE", "IFRAME", "TEXTAREA"]);
const VOID = new Set(["INPUT", "IMG", "BR", "HR", "SOURCE", "WBR", "COL", "AREA", "TRACK", "PARAM"]);

const TOKENS = new Set(["id", "class", "name", "type", "role", "for", "data-qa", "data-qa-popup-error-code"]);
const TEXTS = new Set(["placeholder", "aria-label", "title", "alt"]);
const FLAGS = new Set(["disabled", "hidden", "readonly", "required", "contenteditable", "open", "aria-disabled", "aria-hidden", "aria-modal",
  "aria-live", "aria-expanded", "aria-invalid", "aria-checked", "aria-selected", "aria-busy", "aria-required"]);

// Здесь даже слова интерфейса — часть чужого или личного текста
const PRIVATE = `${SELECTORS.foreignText}, ${SELECTORS.resumeTitle}, pre, [contenteditable]`;

const escape = (s: string) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
const attr = (name: string, value: string) => ` ${name}="${escape(value)}"`;

// По сайту во фрейме видно, чья это капча; остальное в адресе — ключи
function frameHost(src: string): string {
  try {
    return new URL(src, "https://hh.ru/").hostname;
  } catch {
    return "";
  }
}

type Mask = (text: string) => string;

export interface SnapshotOptions {
  // Страница чатов: переписка вокруг, подписи — только целиком из слов интерфейса
  strict?: boolean;
  limit?: number;
}

export function sanitizePage(root: Element, { strict = false, limit = MAX_MARKUP }: SnapshotOptions = {}): string {
  const out: string[] = [];
  let size = 0;
  let cut = false;
  const push = (s: string) => {
    size += s.length;
    out.push(s);
  };

  const attributes = (el: Element, mask: Mask): string => {
    let s = "";
    for (const { name, value } of Array.from(el.attributes)) {
      // Хвост magritte-классов — отпечаток сборки: место занимает, для разбора не нужен
      if (name === "class") s += value.trim() ? attr(name, maskToken(value.replace(/___[\w-]+/g, ""))) : "";
      else if (TOKENS.has(name)) s += attr(name, maskToken(value));
      else if (FLAGS.has(name)) s += attr(name, /^[a-z-]{0,20}$/.test(value) ? value : "");
      else if (TEXTS.has(name)) s += attr(name, mask(value));
      else if (name === "href" && el.tagName === "A") s += attr(name, maskUrl(value));
      // Не src: иначе открытый файл пошёл бы за чужой страницей
      else if (name === "src" && el.tagName === "IFRAME") s += attr("data-snap-src", frameHost(value));
    }
    if (el instanceof HTMLInputElement) {
      if (el.type === "radio" || el.type === "checkbox") {
        if (el.checked) s += attr("data-snap-checked", "");
        if (el.value === "open") s += attr("value", "open");
      } else s += attr("data-snap-filled", el.value ? "yes" : "no");
    }
    if (el instanceof HTMLTextAreaElement) s += attr("data-snap-filled", el.value ? "yes" : "no");
    const style = getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden") s += attr("data-snap-invisible", "");
    return s;
  };

  const walk = (el: Element, outer: Mask) => {
    if (cut) return;
    const tag = el.tagName.toUpperCase();
    if (DROP.has(tag) || el.id === "ap-panel-host") return;
    if (size > limit) {
      cut = true;
      push("<!-- снимок обрезан по размеру -->");
      return;
    }
    const mask = outer === maskAll || el.matches(PRIVATE) ? maskAll : outer;
    const name = tag.toLowerCase();
    push(`<${name}${attributes(el, mask)}>`);
    if (VOID.has(tag)) return;
    if (!EMPTY.has(tag)) {
      const seen = new Map<string, number>();
      const kind = (child: Element) => `${child.tagName} ${maskToken(child.getAttribute("data-qa") ?? "")}`;
      for (const node of Array.from(el.childNodes)) {
        if (node.nodeType === 3) push(escape(mask(node.textContent ?? "")));
        else if (node.nodeType === 1) {
          const child = node as Element;
          const count = (seen.get(kind(child)) ?? 0) + 1;
          seen.set(kind(child), count);
          // Пропускаются только ряды с data-qa: безымянные обёртки могут нести что угодно
          if (count > MAX_SAME && child.hasAttribute("data-qa")) continue;
          walk(child, mask);
        }
      }
      for (const [k, count] of seen)
        if (count > MAX_SAME && !k.endsWith(" ")) push(`<!-- ещё ${count - MAX_SAME}: ${escape(k)} -->`);
    }
    push(`</${name}>`);
  };

  walk(root, strict ? maskStrict : maskText);
  // Окна hh.ru рисует в конце страницы: на длинной странице их нельзя потерять из-за ограничения
  const dialog = cut ? root.querySelector(`${SELECTORS.responseModal}, ${SELECTORS.dialog}`) : null;
  if (dialog) out.push("<!-- окно страницы -->", sanitizePage(dialog, { strict, limit: Math.min(limit, 60_000) }));
  return out.join("");
}
