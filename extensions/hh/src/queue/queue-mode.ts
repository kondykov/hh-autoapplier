import type { ApplyResult } from "../apply/pipeline";
import type { SubmitMode } from "../shared/panel/model";
import type { QuestionAnswer } from "../questions/fill";

// Вакансия из очереди backend (GET /api/queue): только то, что нужно для отклика
export interface QueueItem {
  id: string;
  title: string;
  company: string;
  resume: string | null;
  // Часть названия резюме на hh.ru (match профиля с сервера) — заполняет очередь перед открытием вакансии
  resumeMatch?: string;
  // Письмо под вакансию от LLM backend; нет — расширение берёт свой шаблон
  letter?: string;
  // Ответы LLM на анкету работодателя; есть — конвейер заполнит анкету вместо пропуска
  answers?: QuestionAnswer[];
  // Откликов на вакансию перед своим (#148): прочитано до «Отправить» и хранится с вакансией — hh.ru после отправки
  // загружает новую страницу, и исход сообщает уже она (#169)
  responses?: number;
  // На сервере несколько резюме: какое отправит hh.ru без формы, неизвестно (#201)
  resumeChoice?: boolean;
  // Открытие страницы само отправляет отклик (#201): письмо прикладывается вдогонку
  quick?: boolean;
  // Форма была заполнена и ждала человека (#207): после перезагрузки или ухода со страницы вакансия всё ещё его ждёт
  waiting?: boolean;
}

export type VacancyStatus = "Applied" | "Skipped" | "Failed";

export interface StatusReport {
  status: VacancyStatus;
  reason: string | null;
  // Число откликов на вакансию перед своим (#148): только у Applied и только когда прочиталось со страницы
  responses?: number;
}

// Страница отклика сразу с формой: резюме, письмо, кнопка отправки (или анкета работодателя)
export const responseUrl = (id: string) => `https://hh.ru/applicant/vacancy_response?vacancyId=${encodeURIComponent(id)}`;

// Вакансия с этой страницы — та, что сейчас в работе (hh.ru может перенаправить на региональный поддомен)
export function isPageOf(url: string, id: string): boolean {
  const vacancyId = new URL(url).searchParams.get("vacancyId") ?? url.match(/\/vacancy\/(\d+)/)?.[1];
  return vacancyId === id;
}

// Страница входа или регистрации hh.ru: так выглядит слетевший вход вместо формы отклика (#75, #95; проверено 2026-11-09)
export function isSignInPage(url: string): boolean {
  return /^\/account\/(signup|login)\b/.test(new URL(url).pathname);
}

// Нажимать «Отправить» само расширение не должно — fail-closed: остановленная очередь не отправляет никогда (#49)
export const isDryRun = (queueRunning: boolean, mode: SubmitMode): boolean => !queueRunning || mode !== "auto";

// Очередь всё ещё ведёт вакансию этой страницы: её не остановили и не перезапустили с другой вакансией
export function isQueueOn(queueRunning: boolean, current: QueueItem | null, link: string): boolean {
  if (!queueRunning || !current) return false;
  try {
    return isPageOf(link, current.id);
  } catch {
    return false;
  }
}

// Первая вакансия очереди, которую ещё не пробовали в этом запуске
export const pickNext = (queue: QueueItem[], tried: string[]): QueueItem | null =>
  queue.find((v) => !tried.includes(v.id)) ?? null;

// Сколько неудач подряд очередь терпит, прежде чем остановиться (#75)
export const QUEUE_FAIL_LIMIT = 3;

export const isQueueFailure = (result: ApplyResult): boolean => result === "skipped" || result === "failed" || result === "unclear" || result === "unopened";

// Та же причина, что ставит сбор на сервере (JobApplication.VacancyArchived): по ней сервер узнаёт архив
export const VACANCY_ARCHIVED = "вакансия в архиве";
// И для закрытой hh.ru вакансии (JobApplication.VacancyUnavailable), #99
export const VACANCY_UNAVAILABLE = "вакансия недоступна";

// Отклик ведёт на сайт работодателя (JobApplication.ExternalResponse), #94
export const EXTERNAL_RESPONSE = "отклик только на сайте работодателя";

// hh.ru отправляет отклик сразу при открытии и сам выбирает резюме (#201)
export const QUICK_RESPONSE = "hh.ru отправляет отклик без формы и сам выбирает резюме — откликнуться вручную";

// Режим «нажимаю сам» (#207): «Пропустить» в панели
export const DECLINED = "пропущено вами на форме отклика";

// Страница работодателя вместо вакансии или формы: лидогенерация на hh.ru (/article/…, /vrsurvey/…; проверено 2026-12-22) или чужой сайт.
// Вход, капча и блокировка сюда не входят. То же правило на сервере — HhPageParser.IsEmployerPage
export function isEmployerPage(url: string): boolean {
  const { hostname, pathname } = new URL(url);
  return !(hostname === "hh.ru" || hostname.endsWith(".hh.ru")) || /^\/(article|vrsurvey)\//.test(pathname);
}

// Исход конвейера → статус на сервере. null — серверу ничего не сообщаем (пробный прогон, ручное вмешательство)
export function toStatusReport(result: ApplyResult): StatusReport | null {
  switch (result) {
    case "success":
      return { status: "Applied", reason: null };
    case "outline":
      // Сюда попадает только анкета, вопросы которой не удалось прочитать: остальные уходят на сервер и возвращаются с ответами
      return { status: "Skipped", reason: "анкета работодателя — вопросы не найдены на странице" };
    case "skipped":
      return { status: "Failed", reason: "форма отклика не открылась" };
    case "failed":
      return { status: "Failed", reason: "не удалось выбрать резюме или отправить отклик" };
    case "unclear":
      return { status: "Failed", reason: "отклик не подтверждён — проверить вручную" };
    case "archived":
      return { status: "Skipped", reason: VACANCY_ARCHIVED };
    case "unavailable":
      return { status: "Skipped", reason: VACANCY_UNAVAILABLE };
    case "external":
      return { status: "Skipped", reason: EXTERNAL_RESPONSE };
    case "quick":
      return { status: "Skipped", reason: QUICK_RESPONSE };
    case "declined":
      return { status: "Skipped", reason: DECLINED };
    case "unopened":
    case "away":
    case "limit":
    case "disabled":
    case "dry_run":
    case "stopped":
    case "captcha":
      return null;
  }
}
