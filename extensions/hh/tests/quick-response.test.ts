import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { detectApplyOutcome, isAlreadyRespondedOnPage, isDelivered } from "../src/apply/outcome-detector";
import { pageResponseProber } from "../src/apply/response-probe";
import { attachLateLetter } from "../src/apply/submit";
import { Logger } from "../src/infra/logger";
import { renderDelivered } from "./fixtures/delivered-page";

const ID = "138922163";
const FORM_URL = `https://hh.ru/applicant/vacancy_response?vacancyId=${ID}`;
const VACANCY_URL = `https://hh.ru/vacancy/${ID}`;

const page = (state: unknown) =>
  `<html><body><template id="HH-Lux-InitialState">${JSON.stringify(state).replace(/&/g, "&amp;").replace(/</g, "&lt;")}</template></body></html>`;
const starting = (status: unknown = { usedResumeIds: [] }) =>
  page({ vacancyView: { responseInfo: { doResponse: true } }, applicantVacancyResponseStatuses: { [ID]: status } });

const reply = (body: string, url: string, status = 200) =>
  ({ ok: status < 400, status, url, text: async () => body, json: async () => JSON.parse(body) }) as unknown as Response;

function prober(html: Response | Error, popup?: Response | Error) {
  const calls: { url: string; init?: RequestInit }[] = [];
  const fetchFn = (async (url: string, init?: RequestInit) => {
    calls.push({ url, init });
    const answer = url.includes("/popup") ? popup : html;
    if (!answer || answer instanceof Error) throw answer ?? new Error("лишний запрос");
    return answer;
  }) as unknown as typeof fetch;
  return { probe: pageResponseProber(() => "https://hh.ru/", fetchFn), calls };
}

describe("pageResponseProber: что будет при открытии страницы отклика (#201)", () => {
  it("обычная форма — один запрос, GET", async () => {
    const { probe, calls } = prober(reply(page({ applicantVacancyResponseStatuses: {} }), FORM_URL));
    expect(await probe.check(ID)).toEqual({ state: "form" });
    expect(calls.map((c) => c.url)).toEqual([FORM_URL]);
    expect(calls[0].init?.method).toBeUndefined();
  });

  it("doResponse и quickResponse — hh.ru отправит резюме сам; тип спрашивается без отправки", async () => {
    const { probe, calls } = prober(reply(starting(), VACANCY_URL), reply('{"type":"quickResponse"}', ""));
    expect(await probe.check(ID)).toEqual({ state: "quick" });
    expect(new URL(calls[1].url).searchParams.get("isCheckingResponseType")).toBe("true");
    expect(calls[1].init?.method).toBeUndefined();
  });

  it("doResponse, но откроется окно с формой — открывать можно", async () => {
    const { probe } = prober(reply(starting(), VACANCY_URL), reply('{"type":"modal"}', ""));
    expect(await probe.check(ID)).toEqual({ state: "form" });
  });

  it("тип не прочитан или незнакомый — считается, что отправит", async () => {
    for (const popup of [reply("{}", "", 500), reply('{"type":"something"}', ""), reply("{}", "")])
      expect(await prober(reply(starting(), VACANCY_URL), popup).probe.check(ID)).toEqual({ state: "quick" });
  });

  it("отклик уже есть — страница его не повторит", async () => {
    const { probe } = prober(reply(starting({ usedResumeIds: [1] }), VACANCY_URL));
    expect(await probe.check(ID)).toEqual({ state: "form" });
  });

  it("страница работодателя вместо формы — открывать можно, сбоем не считается", async () => {
    expect(await prober(reply("<html></html>", "https://hh.ru/article/123")).probe.check(ID)).toEqual({ state: "form" });
  });

  it("вход, капча, ошибка, чужая страница и страница без данных", async () => {
    const state = async (res: Response | Error) => (await prober(res).probe.check(ID)).state;
    expect(await state(reply("", "https://hh.ru/account/signup?backurl=x"))).toBe("signin");
    expect(await state(reply("", "https://hh.ru/account/captcha?backurl=x"))).toBe("captcha");
    expect(await state(reply("", FORM_URL, 503))).toBe("unknown");
    expect(await state(reply(starting(), "https://hh.ru/vacancy/1"))).toBe("unknown");
    expect(await state(reply("<html></html>", FORM_URL))).toBe("unknown");
    expect(await state(new Error("Failed to fetch"))).toBe("unknown");
  });
});

describe("«Резюме доставлено» (#201)", () => {
  it("распознаётся как отправленный отклик, а не как форма письма", () => {
    renderDelivered();
    expect(isDelivered()).toBe(true);
    expect(isAlreadyRespondedOnPage()).toBe(true);
    expect(detectApplyOutcome()).toBe("responded");
    renderDelivered({ offerLetter: false });
    expect(isDelivered()).toBe(true);
  });

  it("словарь страницы, описание, соседняя вакансия и уведомление — не признак", () => {
    document.body.innerHTML = `
      <main><template id="HH-Lux-InitialState">{"trl":"Резюме доставлено"}</template><script>"Резюме доставлено"</script>
      <div data-qa="vacancy-description"><b>Резюме доставлено</b></div>
      <div data-qa="vacancy-serp__vacancy"><span>Резюме доставлено</span></div>
      <div role="alert"><span>Резюме доставлено</span></div>
      <p>Когда резюме доставлено, мы вам напишем</p></main>`;
    expect(isDelivered()).toBe(false);
  });
});

describe("attachLateLetter: письмо вдогонку (#201)", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  const attach = async (allowed = () => true, letter = "Здравствуйте!") => {
    const messages: string[] = [];
    const logger = new Logger();
    logger.addSink({ write: (m) => messages.push(m) });
    const result = attachLateLetter(letter, logger, allowed);
    await vi.runAllTimersAsync();
    return { ok: await result, messages };
  };

  it("открывает форму, вписывает и отправляет письмо один раз", async () => {
    const sent = renderDelivered();
    expect((await attach()).ok).toBe(true);
    expect(sent).toEqual(["Здравствуйте!"]);
    expect((await attach()).ok).toBe(true);
    expect(sent).toHaveLength(1);
  });

  it("hh.ru письмо не предложил — видно в журнале", async () => {
    renderDelivered({ offerLetter: false });
    const { ok, messages } = await attach();
    expect(ok).toBe(false);
    expect(messages.join()).toContain("не предложил");
  });

  it("очередь остановили — письмо не уходит", async () => {
    const sent = renderDelivered();
    expect((await attach(() => false)).ok).toBe(false);
    expect(sent).toEqual([]);
  });
});
