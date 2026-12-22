import { isCaptchaVisible } from "../captcha/guard";
import { DELAYS, pause, wait } from "../core/delays";
import { SELECTORS } from "../core/selectors";
import { ensureCoverLetterFieldVisible, fillTextarea, getCoverLetterField } from "../dom/cover-letter";
import { detectPageType } from "../dom/page-type";
import { normalizeText, qs, qsa } from "../dom/query";
import type { Logger } from "../infra/logger";
import { isAlreadyRespondedOnPage, isHhLimitReached, isOutlineDetected } from "./outcome-detector";
import { humanClick } from "../dom/input";
import { responseFormScopes } from "./response-scope";

// dry_run — пробный режим или «нажимаю сам»: форма заполнена, кнопка «Отправить» найдена и активна, но не нажата;
// captcha — капча сразу после нажатия: отклик мог уйти; limit — hh.ru отказал по дневному лимиту (#96), отклик не ушёл
export type SubmitResult = "success" | "outline" | "pending_response" | "disabled" | "unclear" | "failed" | "dry_run" | "captcha" | "limit";

// Кнопки, которые не отправляют форму: «Откликнуться» в выдаче и на странице вакансии открывают форму
const NOT_SUBMIT = `${SELECTORS.applyButton}, ${SELECTORS.vacancyApplyTop}, ${SELECTORS.vacancyApplyBottom}`;

// Только точный текст кнопки и только внутри формы отклика (#168): по вхождению слова можно нажать не ту кнопку
function findButtonByText(root: ParentNode, text: string): HTMLElement | null {
  const usable = (el: Element) => !el.closest(NOT_SUBMIT) && !el.closest("header, nav, footer");
  const nodes = qsa<HTMLElement>('button, [role="button"], a', root);
  const exact = nodes.find((n) => usable(n) && normalizeText(n.textContent) === text);
  if (exact) return exact;
  const label = qsa<HTMLElement>("span", root).find((s) => !s.children.length && usable(s) && normalizeText(s.textContent) === text);
  return (label?.closest('button, [role="button"]') as HTMLElement | null) ?? null;
}

// Кнопка отправки формы, которая на странице сейчас
export function submitButtonNow(): HTMLElement | null {
  // data-qa кнопки отправки — точный признак hh.ru: сначала окно отклика, потом вся страница
  const modal = qs(SELECTORS.responseModal);
  const byQa = (modal && qs<HTMLElement>(SELECTORS.submitButton, modal)) ?? qs<HTMLElement>(SELECTORS.submitButton);
  if (byQa) return byQa;
  const scopes = responseFormScopes();
  for (const text of ["Отправить", "Откликнуться"])
    for (const scope of scopes) {
      const byText = findButtonByText(scope, text);
      if (byText) return byText;
    }
  return null;
}

async function findSubmitButton(timeoutMs = 4000): Promise<HTMLElement | null> {
  const start = Date.now();
  do {
    const button = submitButtonNow();
    if (button) return button;
    if (Date.now() - start >= timeoutMs) return null;
    await wait(200);
  } while (true);
}

// success — только по положительному признаку: «Вы откликнулись» или закрылась форма, открытая при клике.
// Без окна и без поля письма «формы нет» с самого начала — это не признак отправки (#50)
async function waitForSubmitResult(
  startPage: string,
  hadForm: boolean,
  timeoutMs: number,
  questionnaire: boolean,
  captchaHit: () => boolean,
): Promise<SubmitResult> {
  const start = Date.now();
  let closedStreak = 0;
  while (Date.now() - start < timeoutMs) {
    // Первой: капча вместо формы выглядит как «форма закрылась» (#78)
    if (captchaHit()) return "captcha";
    if (isHhLimitReached()) return "limit";
    if (!questionnaire && isOutlineDetected()) return "outline";
    if (detectPageType() !== startPage) return "pending_response";
    if (isAlreadyRespondedOnPage()) return "success";
    const formOpen = qs(SELECTORS.responseModal) || getCoverLetterField();
    if (!formOpen && hadForm) {
      if (++closedStreak >= 2) return "success";
    } else {
      closedStreak = 0;
    }
    await wait(300);
  }
  return captchaHit() ? "captcha" : "unclear";
}

async function waitFor<T>(find: () => T | null, timeoutMs: number): Promise<T | null> {
  const start = Date.now();
  do {
    const found = find();
    if (found) return found;
    await wait(200);
  } while (Date.now() - start < timeoutMs);
  return null;
}

// Письмо вдогонку к отклику, который hh.ru отправил без формы (#201). Отклик уже ушёл: неудача — только запись в журнал.
// allowed перечитывается перед каждым нажатием: остановленная очередь и пробный режим ничего не отправляют
export async function attachLateLetter(letter: string, logger: Logger, allowed: () => boolean): Promise<boolean> {
  const isSent = () => qs(SELECTORS.lateLetterSent) !== null;
  const field = () => qs<HTMLTextAreaElement>(SELECTORS.lateLetterInput);
  const failed = (why: string) => {
    logger.log(`Отклик ушёл без письма: ${why}`, "warn");
    return false;
  };

  if (isSent()) return true;
  if (!letter.trim()) return failed("письма нет");
  const place = await waitFor(() => field() ?? qs<HTMLElement>(SELECTORS.lateLetterOpen), 4000);
  if (!place) return failed("hh.ru не предложил приложить письмо");
  let textarea = field();
  if (!textarea) {
    if (!(await humanClick((place.closest("button, [role='button']") as HTMLElement | null) ?? place, allowed))) return failed("очередь остановлена");
    textarea = await waitFor(field, 4000);
  }
  if (!textarea) return failed("поле письма не открылось");

  fillTextarea(textarea, letter);
  await pause(DELAYS.small);
  const submit = await waitFor(() => qs<HTMLElement>(SELECTORS.lateLetterSubmit), 4000);
  if (!submit) return failed("кнопка отправки письма не найдена");
  if (isInactive(submit)) return failed("кнопка отправки письма неактивна");
  if (!(await humanClick(submit, allowed))) return failed("очередь остановлена");
  if (!(await waitFor(() => isSent() || !field() || null, 8000))) return failed("hh.ru не подтвердил письмо, проверьте отклик вручную");
  logger.log("Сопроводительное письмо приложено к отправленному отклику", "success");
  return true;
}

// Кнопка неактивна: hh.ru помечает это атрибутом disabled или aria-disabled
export const isInactive = (el: HTMLElement) => (el as HTMLButtonElement).disabled || el.getAttribute("aria-disabled") === "true";

export async function attachLetterAndSubmit(
  letter: string,
  logger: Logger,
  // Не нажимать «Отправить» (пробный режим, «нажимаю сам»); функция — перечитывается перед самым кликом
  dryRun: boolean | (() => boolean) = false,
  // Анкета уже заполнена ответами: её вопросы на странице — не повод останавливаться
  questionnaire = false,
  // Сразу перед нажатием «Отправить»: записать, что отклик уходит, и учесть его в лимитах
  beforeClick?: () => Promise<void>,
  // Капча, пока ждём исход клика
  captchaHit: () => boolean = isCaptchaVisible,
): Promise<SubmitResult> {
  if (!questionnaire && isOutlineDetected()) return "outline";

  let textarea = getCoverLetterField() ?? (await ensureCoverLetterFieldVisible());
  for (let i = 0; i < 8 && !textarea; i++) {
    await wait(250);
    textarea = getCoverLetterField();
  }

  if (textarea) {
    fillTextarea(textarea, letter);
    logger.log("Сопроводительное письмо вставлено", "success");
    await pause(DELAYS.small);
  } else {
    logger.log("Поле письма не найдено, отправляю без письма", "warn");
  }

  if (!questionnaire && isOutlineDetected()) return "outline";

  const submit = await findSubmitButton();
  if (!submit) {
    logger.log('Кнопка "Отправить" не найдена', "warn");
    return "failed";
  }
  const real = (submit.closest("button") as HTMLButtonElement | null) ?? submit;
  if (isInactive(submit) || isInactive(real)) {
    logger.log('Кнопка "Отправить" неактивна. Возможно, нужно выбрать резюме.', "warn");
    return "disabled";
  }

  const isDry = typeof dryRun === "function" ? dryRun : () => dryRun;
  if (isDry()) {
    logger.log('Форма заполнена, кнопка "Отправить" активна — не нажимаю', "step");
    return "dry_run";
  }

  const startPage = detectPageType();
  const hadForm = !!(qs(SELECTORS.responseModal) || getCoverLetterField());
  submit.scrollIntoView({ block: "center", inline: "center" });
  if (!(await humanClick(submit, () => !isDry(), beforeClick))) {
    logger.log('Режим очереди изменился перед нажатием: "Отправить" не нажата', "warn");
    return "dry_run";
  }
  logger.log('Нажата кнопка "Отправить"', "step");
  return waitForSubmitResult(startPage, hadForm, 8000, questionnaire, captchaHit);
}
