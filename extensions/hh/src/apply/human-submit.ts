import { getCoverLetterField } from "../dom/cover-letter";
import { SELECTORS } from "../core/selectors";
import { qs } from "../dom/query";
import { isInactive, submitButtonNow } from "./submit";

// hh.ru отвечает на нажатие за это время: закрывшаяся позже форма — уже не исход нажатия
export const PRESS_SETTLE_MS = 8000;

export const isFormOpen = () => !!(qs(SELECTORS.responseModal) || getCoverLetterField());

// Режим «нажимаю сам» (#207): ловит нажатие «Отправить» человеком. Само нажатие не задерживается и не повторяется —
// только отметка «отклик уходит» и лимиты, сразу: после нажатия hh.ru может загрузить новую страницу.
// Клик расширения и скриптов страницы (isTrusted === false) человеком не считается
export class HumanSubmit {
  // Когда нажали в последний раз; null — ещё не нажимали
  pressedAt: number | null = null;

  // У формы было окно или поле письма: только тогда «формы больше нет» что-то значит (#50)
  hadForm = false;

  private marking: Promise<void> | null = null;

  constructor(private counts: () => boolean, private onSubmit: () => Promise<void>) {}

  start(): void {
    window.addEventListener("click", this.onClick, true);
    window.addEventListener("submit", this.onFormSubmit, true);
  }

  stop(): void {
    window.removeEventListener("click", this.onClick, true);
    window.removeEventListener("submit", this.onFormSubmit, true);
  }

  // Отклик учитывается один раз, сколько бы раз ни нажали
  mark(): Promise<void> {
    this.marking ??= this.onSubmit();
    return this.marking;
  }

  get settling(): boolean {
    return this.pressedAt !== null && Date.now() - this.pressedAt < PRESS_SETTLE_MS;
  }

  private press(): void {
    if (!this.counts()) return;
    this.pressedAt = Date.now();
    this.hadForm = isFormOpen();
    // Ошибку записи увидит тот, кто ждёт исход: он вызовет mark() и получит тот же результат
    this.mark().catch(() => {});
  }

  private onClick = (event: Event) => {
    if (!event.isTrusted) return;
    const button = submitButtonNow();
    const real = button?.closest<HTMLElement>("button") ?? button;
    if (!button || !real || isInactive(button) || isInactive(real)) return;
    if (real.contains(event.target as Node)) this.press();
  };

  // Отправка с клавиатуры: Enter в поле формы
  private onFormSubmit = (event: Event) => {
    const button = submitButtonNow();
    if (event.isTrusted && button && button.closest("form") === event.target) this.press();
  };
}
