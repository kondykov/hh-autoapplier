import { SELECTORS } from "../core/selectors";
import { getCoverLetterField } from "../dom/cover-letter";
import { normalizeText, qs, qsa } from "../dom/query";

// Форма отклика (#168), от узкой области к широкой: окно отклика; иначе <form> вокруг резюме, анкеты или письма
// (кроме отдельной формы письма cover-letter-*) и <main> страницы отклика. Шапка, меню и подвал hh.ru — не форма
export function responseFormScopes(): Element[] {
  const modal = qs(SELECTORS.responseModal);
  if (modal) return [modal];
  const anchors = [qs(SELECTORS.resumeTitle), qs(SELECTORS.taskBody), getCoverLetterField(), qs(SELECTORS.coverLetterToggle), qs(SELECTORS.addCoverLetterBtn)];
  const scopes: Element[] = [];
  for (const anchor of anchors) {
    const form = anchor?.closest('form:not([id^="cover-letter-"])');
    if (form && !scopes.includes(form)) scopes.push(form);
  }
  const main = qs("main");
  if (main && !scopes.includes(main)) scopes.push(main);
  return scopes.length ? scopes : [document.body];
}

const SKIP_TAGS = new Set(["SCRIPT", "STYLE", "TEMPLATE", "NOSCRIPT"]);

const isHidden = (el: Element) => el.hasAttribute("hidden") || el.getAttribute("aria-hidden") === "true";

// Текст, который видит человек: без скриптов, скрытых блоков и текста работодателя (#168)
export function visibleText(root: Element): string {
  if (SKIP_TAGS.has(root.tagName) || isHidden(root) || root.closest(SELECTORS.foreignText)) return "";
  const parts: string[] = [];
  const walk = (el: Element) => {
    for (const node of Array.from(el.childNodes)) {
      if (node.nodeType === 3) parts.push(node.textContent ?? "");
      else if (node.nodeType === 1) {
        const child = node as Element;
        if (SKIP_TAGS.has(child.tagName) || isHidden(child) || child.matches(SELECTORS.foreignText)) continue;
        walk(child);
      }
    }
  };
  walk(root);
  return normalizeText(parts.join(" "));
}

// Блоки, где hh.ru показывает исход отклика: форма и уведомления страницы
export function noticeBlocks(): Element[] {
  return [...responseFormScopes(), ...qsa(SELECTORS.pageNotice)];
}
