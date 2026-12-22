import { SELECTORS } from "../core/selectors";

// Данные страницы hh.ru, скачанной запросом: JSON в template#HH-Lux-InitialState.
// null — шаблона нет; битый JSON — исключение
export function readInitialState<T>(html: string): T | null {
  const doc = new DOMParser().parseFromString(html, "text/html");
  const el = doc.querySelector<HTMLTemplateElement>(SELECTORS.pageInitialState);
  // В браузере текст шаблона лежит в content, а не в самом элементе
  const json = el?.content?.textContent || el?.textContent;
  return json ? (JSON.parse(json) as T) : null;
}
