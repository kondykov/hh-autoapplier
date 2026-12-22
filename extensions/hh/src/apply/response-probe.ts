import { readInitialState } from "../dom/initial-state";
import { isEmployerPage, isPageOf, isSignInPage } from "../queue/queue-mode";

// Что произойдёт, если открыть /applicant/vacancy_response?vacancyId=… (#201). У части вакансий hh.ru вместо формы отдаёт страницу
// вакансии с responseInfo.doResponse, и её скрипт сразу начинает отклик: спрашивает тип у /applicant/vacancy_response/popup
// и при quickResponse сам отправляет резюме — без формы и без нажатия (скрипты hh.ru, прочитаны 2026-12-22; вживую не проверялось).
// Запрос fetch скрипты страницы не выполняет, поэтому узнать тип заранее безопасно.
// form — откроется форма или окно с формой; quick — hh.ru отправит резюме сам; signin и captcha — вместо формы вход или капча;
// unknown — узнать не удалось
export type ResponseProbe = { state: "form" } | { state: "quick" } | { state: "signin" } | { state: "captcha" } | { state: "unknown"; error: string };

export interface ResponseProber {
  check(id: string): Promise<ResponseProbe>;
}

interface PageState {
  vacancyView?: { responseInfo?: { doResponse?: unknown } | null } | null;
  applicantVacancyResponseStatuses?: Record<string, { alreadyApplied?: unknown; usedResumeIds?: unknown[] } | undefined>;
}

const RESPONSE_PATH = "/applicant/vacancy_response";

// Типы, при которых скрипт страницы не отправляет отклик сам: окно с формой, анкета, вход, нет резюме, отклик уже есть
const SAFE_TYPES = new Set(["modal", "test-required", "need-login", "no-resumes", "alreadyApplied"]);

// Начнёт ли скрипт страницы отклик сам: то же условие, что в скрипте hh.ru. null — по странице не понять
export function startsResponse(html: string, id: string): boolean | null {
  let state: PageState | null;
  try {
    state = readInitialState<PageState>(html);
  } catch {
    return null;
  }
  if (!state) return null;
  if (state.vacancyView?.responseInfo?.doResponse !== true) return false;
  const status = state.applicantVacancyResponseStatuses?.[id];
  return !(status?.alreadyApplied || status?.usedResumeIds?.length);
}

// Запросы с cookie на тот же домен: без входа hh.ru отвечает страницей регистрации
export function pageResponseProber(origin: () => string, fetchFn: typeof fetch = (input, init) => fetch(input, init), timeoutMs = 10000): ResponseProber {
  return {
    async check(id) {
      const abort = new AbortController();
      const timer = setTimeout(() => abort.abort(), timeoutMs);
      const get = (path: string, params: Record<string, string>) => {
        const url = new URL(path, origin());
        url.search = new URLSearchParams(params).toString();
        return fetchFn(url.toString(), { credentials: "same-origin", signal: abort.signal });
      };
      try {
        const page = await get(RESPONSE_PATH, { vacancyId: id });
        const path = new URL(page.url || RESPONSE_PATH, origin()).pathname;
        if (/captcha/i.test(path)) return { state: "captcha" };
        if (page.url && isSignInPage(page.url)) return { state: "signin" };
        if (!page.ok) return { state: "unknown", error: `ответ ${page.status}` };
        // Страница работодателя вместо формы (#94) сама ничего не отправляет: очередь откроет её и пропустит вакансию с причиной
        if (page.url && isEmployerPage(page.url)) return { state: "form" };
        if (page.url && !isPageOf(page.url, id)) return { state: "unknown", error: `открылась страница ${path}` };

        const starts = startsResponse(await page.text(), id);
        if (starts === null) return { state: "unknown", error: "на странице нет данных" };
        if (!starts) return { state: "form" };

        // Тот же запрос типа, что делает сам hh.ru: с isCheckingResponseType отклик не отправляется
        const popup = await get(`${RESPONSE_PATH}/popup`, {
          isTest: "no", lux: "true", withoutTest: "no", isCheckingResponseType: "true", isChatWithoutResponse: "false", vacancyId: id,
        });
        const type = popup.ok ? ((await popup.json()) as { type?: unknown } | null)?.type : undefined;
        // Тип не прочитан — считаем худшее: страница отправит отклик сама
        return typeof type === "string" && SAFE_TYPES.has(type) ? { state: "form" } : { state: "quick" };
      } catch (e) {
        return { state: "unknown", error: (e as Error).name === "AbortError" ? "нет ответа" : (e as Error).message };
      } finally {
        clearTimeout(timer);
      }
    },
  };
}
