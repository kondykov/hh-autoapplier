import { wait } from "../core/delays";
import { visibleText } from "../apply/response-scope";
import { SELECTORS, TEXT_MARKERS } from "../core/selectors";
import { qs, qsa } from "../dom/query";

const isDrawn = (el: Element) => {
  for (let node: Element | null = el; node; node = node.parentElement) {
    const { display, visibility } = getComputedStyle(node);
    if (display === "none" || visibility === "hidden" || node.hasAttribute("hidden")) return false;
  }
  return true;
};

// Окно с заданием занимает место на экране; невидимая проверка (значок reCAPTCHA) человека не ждёт
function isTaskFrame(frame: Element): boolean {
  if (frame.closest(SELECTORS.captchaBadge) || !isDrawn(frame)) return false;
  if (frame.closest(SELECTORS.dialog)) return true;
  const { width, height, bottom } = frame.getBoundingClientRect();
  return width >= 200 && height >= 60 && bottom > 0;
}

// Капча, которую должен решить человек (#203): поле hh.ru, страница /captcha, окно «Пройдите капчу», SmartCaptcha или reCAPTCHA в iframe.
// Текст ищется только в открытом окне: те же слова есть в словаре внутри страниц hh.ru и бывают в описаниях
export const isCaptchaVisible = (): boolean =>
  qs(SELECTORS.captcha) !== null ||
  /\/(?:show)?captcha(?:\/|$)/i.test(location.pathname) ||
  qsa(SELECTORS.captchaFrame).some(isTaskFrame) ||
  qsa(SELECTORS.dialog).some((dialog) => isDrawn(dialog) && TEXT_MARKERS.captcha.test(visibleText(dialog)));

// Следит за капчей, пока она на странице; останавливает очередь до её решения человеком
export class CaptchaGuard {
  private hit = false;
  private timer: ReturnType<typeof setInterval> | undefined;
  private shown = false;

  constructor(private onChange: (shown: boolean) => void, private pollMs = 1000) {}

  start(): void {
    this.timer = setInterval(() => this.tick(), this.pollMs);
    this.tick();
  }

  stop(): void {
    clearInterval(this.timer);
  }

  private tick(): void {
    const now = isCaptchaVisible();
    if (now) this.hit = true;
    if (now !== this.shown) {
      this.shown = now;
      this.onChange(now);
    }
  }

  // true, если капча появлялась с прошлого вызова: текущий шаг мог быть сорван и его надо повторить
  consumeHit(): boolean {
    const was = this.hit || isCaptchaVisible();
    this.hit = false;
    return was;
  }

  async waitUntilClear(): Promise<boolean> {
    if (!isCaptchaVisible()) return false;
    while (isCaptchaVisible()) await wait(this.pollMs);
    await wait(this.pollMs * 2);
    return true;
  }
}
