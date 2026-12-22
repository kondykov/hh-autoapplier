import { afterEach, describe, expect, it } from "vitest";
import { CaptchaGuard, isCaptchaVisible } from "../src/captcha/guard";

const setUrl = (url: string) => (window as unknown as { happyDOM: { setURL(url: string): void } }).happyDOM.setURL(url);

describe("виды капчи (#203)", () => {
  afterEach(() => {
    document.body.innerHTML = "";
    setUrl("https://hh.ru/");
  });

  const FRAME = '<iframe src="https://smartcaptcha.yandexcloud.net/checkbox"></iframe>';
  const sized = (rect: Partial<DOMRect>) => {
    document.querySelector("iframe")!.getBoundingClientRect = () => ({ width: 0, height: 0, bottom: 0, ...rect }) as DOMRect;
  };

  it.each([
    ["окно hh.ru «Пройдите капчу»", '<div role="dialog"><h2>Пройдите капчу</h2><p>Введите текст с картинки</p></div>'],
    ["окно с просьбой подтвердить", '<div aria-modal="true"><p>Чтобы подтвердить, что вы не робот, введите текст с картинки:</p></div>'],
    ["SmartCaptcha в окне", `<div role="dialog"><h2>Проверка</h2>${FRAME}</div>`],
  ])("%s", (_name, html) => {
    document.body.innerHTML = html;
    expect(isCaptchaVisible()).toBe(true);
  });

  it("SmartCaptcha на странице — если занимает место на экране", () => {
    document.body.innerHTML = FRAME;
    sized({ width: 300, height: 100, bottom: 400 });
    expect(isCaptchaVisible()).toBe(true);
    sized({ width: 300, height: 100, bottom: -9000 });
    expect(isCaptchaVisible()).toBe(false);
  });

  it("страница капчи по адресу", () => {
    setUrl("https://hh.ru/account/captcha?backurl=%2F");
    expect(isCaptchaVisible()).toBe(true);
    setUrl("https://hh.ru/vacancy/1?from=captcha");
    expect(isCaptchaVisible()).toBe(false);
  });

  it.each([
    ["словарь внутри страницы", '<template id="HH-Lux-InitialState">{"t":"Пройдите капчу"}</template><script>"Пройдите капчу"</script>'],
    ["описание вакансии", '<div data-qa="vacancy-description">Пройдите капчу в нашем продукте</div>'],
    ["описание вакансии в окне", '<div role="dialog"><h2>Отклик</h2><div data-qa="vacancy-description">Пройдите капчу</div></div>'],
    ["скрытое окно", '<div role="dialog" style="display: none">Пройдите капчу</div>'],
    ["невидимая reCAPTCHA", '<div class="grecaptcha-badge"><iframe src="https://www.google.com/recaptcha/api2/anchor?size=invisible"></iframe></div>'],
    ["обычное окно отклика", '<div role="dialog" data-qa="vacancy-response-popup"><h2>Отклик на вакансию</h2></div>'],
  ])("не капча: %s", (_name, html) => {
    document.body.innerHTML = html;
    expect(isCaptchaVisible()).toBe(false);
  });
});

describe("captcha guard", () => {
  it("обнаруживает капчу и ждёт её исчезновения", async () => {
    document.body.innerHTML = '<input data-qa="account-captcha-input" />';
    expect(isCaptchaVisible()).toBe(true);
    const guard = new CaptchaGuard(() => {}, 10);
    setTimeout(() => (document.body.innerHTML = ""), 50);
    expect(await guard.waitUntilClear()).toBe(true);
    expect(isCaptchaVisible()).toBe(false);
    expect(await guard.waitUntilClear()).toBe(false);
  });

  it("consumeHit помнит появление капчи", () => {
    document.body.innerHTML = '<img data-qa="account-captcha-picture" />';
    const changes: boolean[] = [];
    const guard = new CaptchaGuard((s) => changes.push(s), 10);
    guard.start();
    document.body.innerHTML = "";
    expect(guard.consumeHit()).toBe(true);
    expect(guard.consumeHit()).toBe(false);
    guard.stop();
    expect(changes).toEqual([true]);
  });
});
