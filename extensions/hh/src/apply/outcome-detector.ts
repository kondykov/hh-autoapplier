import { DELAYS, wait } from "../core/delays";
import { HH_LIMIT, SELECTORS, TEXT_MARKERS } from "../core/selectors";
import { getCoverLetterField } from "../dom/cover-letter";
import { detectPageType } from "../dom/page-type";
import { normalizeText, qs, qsa } from "../dom/query";
import { noticeBlocks, visibleText } from "./response-scope";

export type ApplyOutcome = "outline" | "modal" | "response" | "letter" | "responded" | "none";

const OUTLINE_SHORT = "ответить на несколько вопросов";
const OUTLINE_FULL = "Для отклика необходимо ответить на несколько вопросов";
// После «Отклик зарегистрирован» может последовать редирект на вопросы работодателя
const HYBRID_GRACE_MS = 2500;

const pageText = () => normalizeText(document.body.textContent);

// Метка «Вы откликнулись» короткая (кнопка, плашка): длинный текст с этими словами — описание или подсказка, а не статус
const RESPONDED_LABEL_MAX = 60;

// Точный признак hh.ru «Вы откликнулись» о текущей вакансии. До нажатия «Отправить» доверяем только ему (#168):
// короткая метка где-то на странице (уведомление, история) может говорить о другой вакансии
export const hasRespondedMarker = () =>
  qsa(SELECTORS.alreadyRespondedText).some(marker => !marker.closest(SELECTORS.notCurrentVacancy));

// «Резюме доставлено» (#201): hh.ru отправил отклик сам, без формы. Признак — data-qa блока или заголовок ровно с этими словами
// в тексте страницы: та же фраза есть в словаре внутри страницы, а всплывающее уведомление может быть о другой вакансии
export const isDelivered = () =>
  qsa(SELECTORS.deliveredMark).some(mark => !mark.closest(SELECTORS.notCurrentVacancy)) ||
  qsa("main *, #HH-React-Root *").some(el =>
    !el.children.length && normalizeText(el.textContent) === TEXT_MARKERS.delivered &&
    !el.closest(`${SELECTORS.notCurrentVacancy}, ${SELECTORS.pageNotice}, script, template`));

// После нажатия «Отправить»: точный признак или короткая метка вне чужих блоков
export function isAlreadyRespondedOnPage(): boolean {
  if (hasRespondedMarker() || isDelivered()) return true;

  // Запасной поиск по тексту — по всей странице, кроме карточек других вакансий, описания и похожих (#110).
  // Только кнопки отклика было мало: после отправки hh.ru показывает метку в другом блоке и отклик считался неудачей
  for (const owner of qsa("body *")) {
    const own = Array.from(owner.childNodes).some(n => n.nodeType === 3 && normalizeText(n.textContent).includes(TEXT_MARKERS.alreadyResponded));
    if (!own || owner.closest(SELECTORS.notCurrentVacancy)) continue;
    if (normalizeText(owner.textContent).length <= RESPONDED_LABEL_MAX) return true;
  }
  return false;
}

// hh.ru отказал в отклике по дневному лимиту аккаунта (#96): отклик не ушёл, вакансия остаётся в очереди.
// code — блок ошибки с кодом лимита; text — только формулировка в видимом тексте формы или уведомления (#168):
// по ней очередь останавливается, но свой счётчик не исчерпывается
export type HhLimitSignal = "code" | "text";

export function hhLimitSignal(): HhLimitSignal | null {
  if (qs(HH_LIMIT.selector)) return "code";
  return noticeBlocks().some(block => HH_LIMIT.text.test(visibleText(block))) ? "text" : null;
}

export const isHhLimitReached = () => hhLimitSignal() !== null;

// После нажатия «Отправить» hh.ru увёл в чаты или отклики: так он открывает переписку по только что отправленному отклику
export const isChatAfterSubmit = (url: string = location.href) => detectPageType(url) === "chat";

export function isOutlineDetected(): boolean {
  // На странице отклика подзаголовок «Для отклика необходимо ответить на несколько вопросов» есть всегда,
  // и у вакансий без анкеты (проверено вживую 2026-10-25) — анкету выдают только блоки вопросов
  if (detectPageType() === "response")
    return !!(qs(SELECTORS.taskBody) || qs(SELECTORS.employerAskingForTest));
  const modal = qs(SELECTORS.responseModal);
  if (modal && normalizeText(modal.textContent).includes(OUTLINE_SHORT)) return true;
  if ((qs(SELECTORS.employerAskingForTest) || qs(SELECTORS.taskBody)) && !modal) return true;
  const desc = qs(SELECTORS.titleDescription);
  if (desc && normalizeText(desc.textContent).includes(OUTLINE_SHORT)) return true;
  return pageText().includes(OUTLINE_FULL);
}

export const hasLetterPlace = () =>
  !!(getCoverLetterField() || qs(SELECTORS.coverLetterToggle) || qs(SELECTORS.addCoverLetterBtn));

export function detectApplyOutcome(): ApplyOutcome | null {
  if (isOutlineDetected()) return "outline";
  // Раньше письма: у доставленного отклика на странице есть своя форма письма
  if (isDelivered()) return "responded";
  if (qs(SELECTORS.responseModal)) return "modal";
  if (detectPageType() === "response") return hasRespondedMarker() ? "responded" : "response";
  if (hasLetterPlace()) return "letter";
  return null;
}

// Исход подтверждается двумя одинаковыми результатами подряд
export async function waitForApplyOutcome(timeoutMs = 8000): Promise<ApplyOutcome> {
  const start = Date.now();
  let previous: ApplyOutcome | null = null;
  while (Date.now() - start < timeoutMs) {
    const outcome = detectApplyOutcome();
    if (outcome === "outline") return "outline";
    if (outcome && outcome === previous) {
      return outcome === "responded" ? await confirmResponded() : outcome;
    }
    previous = outcome;
    await wait(300);
  }
  return "none";
}

async function confirmResponded(): Promise<ApplyOutcome> {
  const graceEnd = Date.now() + HYBRID_GRACE_MS;
  while (Date.now() < graceEnd) {
    await wait(DELAYS.short);
    if (isOutlineDetected()) return "outline";
  }
  return detectApplyOutcome() === "outline" ? "outline" : "responded";
}
