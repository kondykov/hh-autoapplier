// Подписи и форматы, общие для разделов
import { el, Pill, type IconName, type Tone } from "@hh-autoapplier/ui";
import type { Vacancy } from "./api/types";

export const STATUSES: Record<string, string> = {
  New: "новая", Pending: "ждёт оценки", Review: "на проверке", Questionnaire: "анкета", Queued: "в очереди",
  Applied: "отклик отправлен", Invited: "приглашение", Interview: "собеседование", Rejected: "отказ", Skipped: "пропущена", Failed: "ошибка",
};

// Вид состояния (#248): значок и тон. Отказ — итог (серый с минусом), ошибка — сбой (красный с треугольником)
export const STATUS_LOOK: Record<string, { icon: IconName; tone?: Tone }> = {
  New: { icon: "clock" }, Pending: { icon: "clock" }, Review: { icon: "review", tone: "warn" }, Questionnaire: { icon: "review", tone: "warn" },
  Queued: { icon: "clock", tone: "info" }, Applied: { icon: "send" }, Invited: { icon: "star", tone: "ok" }, Interview: { icon: "calendar", tone: "ok" },
  Rejected: { icon: "minus", tone: "rej" }, Skipped: { icon: "pause" }, Failed: { icon: "alert", tone: "bad" },
};
// Метка состояния; manual — ждёт отклика человека
export function statusPill(status: string, manual = false): HTMLSpanElement {
  if (status === "Queued" && manual) return Pill("ждёт вашего отклика", { icon: "hand", tone: "warn" });
  const pill = Pill(STATUSES[status] ?? status, STATUS_LOOK[status]);
  if (!STATUS_LOOK[status]?.tone) pill.classList.add("plain");
  return pill;
}

export const date = (value: string | number | null | undefined): string =>
  (value ? new Date(value).toLocaleString("ru-RU", { dateStyle: "short", timeStyle: "short" }) : "");

// «1 вакансия», «2 вакансии», «5 вакансий»
export const plural = (n: number, one: string, few: string, many: string) => {
  const d = n % 10, h = n % 100;
  return `${n} ${d === 1 && h !== 11 ? one : d >= 2 && d <= 4 && (h < 12 || h > 14) ? few : many}`;
};

export function vacancyRegions(vacancy: Pick<Vacancy, "area" | "otherRegions">): string {
  const regions = [vacancy.area, ...(vacancy.otherRegions ?? []).map(variant => variant.region)].filter(Boolean);
  return [...new Set(regions)].join(", ");
}

// «5 мин назад», «3 ч назад», «2 дн назад»; now — для тестов
export function ago(value: string | number, now = Date.now()): string {
  const minutes = Math.max(0, Math.floor((now - new Date(value).getTime()) / 60000));
  if (minutes < 1) return "только что";
  if (minutes < 60) return `${minutes} мин назад`;
  const hours = Math.floor(minutes / 60);
  return hours < 24 ? `${hours} ч назад` : `${Math.floor(hours / 24)} дн назад`;
}

// Сайты вакансий (#32), ключи — как на сервере (VacancySites)
export const SOURCES: Record<string, { name: string; color: string }> = {
  hh: { name: "hh.ru", color: "var(--src-hh)" },
  habr: { name: "Хабр Карьера", color: "var(--src-habr)" },
};
export const sourceName = (v: Pick<Vacancy, "source">) => SOURCES[v.source ?? "hh"]?.name ?? v.source ?? "";
// Откликается человек: расширение работает только на hh.ru
export const isManual = (v: Pick<Vacancy, "source">) => (v.source ?? "hh") !== "hh";
export const sourcePill = (v: Pick<Vacancy, "source">) => {
  const s = SOURCES[v.source ?? "hh"] ?? { name: v.source ?? "", color: "var(--src-other)" };
  return Pill(s.name, { dot: s.color, title: "Источник вакансии" });
};

// Конкуренция (#148, #97): метка с числом откликов на hh.ru — при сборе и последнее: перед своим откликом, а до него — на сегодня («156 → 180»)
export function responses(v: Pick<Vacancy, "responsesAtCollect" | "responsesAtApply" | "responsesNow">): { text: string; title: string } | null {
  const { responsesAtCollect: collect, responsesAtApply: apply } = v;
  // До своего отклика — текущее число, если оно изменилось
  const now = apply == null && v.responsesNow !== collect ? v.responsesNow : null;
  const last = apply ?? now;
  if (collect == null && last == null) return null;
  const text = collect != null && last != null ? `${collect} → ${last}` : String(collect ?? last);
  const title = [collect != null && `откликов на hh.ru при сборе: ${collect}`, apply != null && `перед своим откликом: ${apply}`, now != null && `сейчас: ${now}`].filter(Boolean).join("; ");
  return { text, title };
}
export function responsesPill(v: Parameters<typeof responses>[0]): HTMLSpanElement | null {
  const r = responses(v);
  return r && Pill(`откликов ${r.text}`, { title: r.title });
}

// hh.ru отдаёт валюту кодом (RUR)
const CURRENCIES: Record<string, string> = { RUR: "₽", RUB: "₽", USD: "$", EUR: "€" };

export function salary(v: Pick<Vacancy, "salaryFrom" | "salaryTo" | "salaryCurrency">): string | null {
  if (v.salaryFrom == null && v.salaryTo == null) return null;
  const range = [v.salaryFrom != null ? `от ${v.salaryFrom.toLocaleString("ru-RU")}` : "", v.salaryTo != null ? `до ${v.salaryTo.toLocaleString("ru-RU")}` : ""];
  return `${range.filter(Boolean).join(" ")} ${CURRENCIES[v.salaryCurrency ?? ""] ?? v.salaryCurrency ?? ""}`.trim();
}

// Список вариантов для <select>: [[value, text]]
export const options = (pairs: [string, string][]) => pairs.map(([value, textContent]) => el("option", { value, textContent }));

// Слова через запятую или с новой строки
export const lines = (text: string) => text.split(/[\n,]/).map((s) => s.trim()).filter(Boolean);
