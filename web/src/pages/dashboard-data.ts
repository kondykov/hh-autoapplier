// Дашборд (#121): числа считает сервер (GET /api/dashboard), здесь — подписи и раскладка для kit. Без DOM — проверяется тестами
import type { CompetitionRow, Dashboard } from "../api/types";
import { plural } from "../format";

// Первая полоса (#248): сколько дел ждёт и что нового за период
export function headline(todo: number, good: number): string {
  const tasks = todo ? `Вас ${todo % 10 === 1 && todo % 100 !== 11 ? "ждёт" : "ждут"} ${plural(todo, "дело", "дела", "дел")}.` : "Всё разобрано.";
  return good ? `${tasks} И есть хорошие новости.` : tasks;
}

export function lead(d: Pick<Dashboard, "period" | "totals">): string {
  const { invited, interviews, sent } = d.totals;
  const news = [invited && plural(invited, "приглашение", "приглашения", "приглашений"), interviews && plural(interviews, "собеседование", "собеседования", "собеседований")].filter(Boolean).join(" и ");
  const period = `За ${plural(d.period, "день", "дня", "дней")}`;
  if (news) return `${period}: ${news}. Письма и черновики готовит робот, решение за вами.`;
  return sent ? `${period} отправлено ${plural(sent, "отклик", "отклика", "откликов")}, приглашений пока нет.` : `${period} откликов не было.`;
}

// Надзаголовок: время суток и дата
export function kicker(now = new Date()): string {
  const h = now.getHours();
  const part = h < 5 ? "ночь" : h < 12 ? "утро" : h < 18 ? "день" : "вечер";
  return `Сводка на ${part} · ${now.toLocaleDateString("ru-RU", { weekday: "long", day: "numeric", month: "long" })}`;
}

// Конкуренция (#148): разрезы исходов по числу откликов на вакансию
export const COMPETITION_SLICES = [
  { value: "atApply", label: "перед откликом" },
  { value: "atCollect", label: "при сборе" },
  { value: "growth", label: "прирост" },
] as const;

export type CompetitionSlice = (typeof COMPETITION_SLICES)[number]["value"];

// Строки таблицы: корзина, отправлено, приглашение, отказ, молчание, доля приглашений. Старый сервер без разреза — пусто;
// ничего не отправлено за период — тоже пусто (таблица из нулей ничего не говорит)
export function competitionRows(d: Dashboard, slice: CompetitionSlice): [string, number, number, number, number, number][] {
  const rows: CompetitionRow[] = d.competition?.[slice] ?? [];
  if (!rows.some((r) => r.sent)) return [];
  return rows.map((r) => [r.bucket, r.sent, r.invited, r.rejected, r.silent, r.sent ? Math.round((r.invited / r.sent) * 100) : 0]);
}

export const PERIODS = [7, 30, 90] as const;

// Выбранный период помнит браузер (#197); хранилище недоступно или значение чужое — 30 дней
export function savedPeriod(): number {
  try {
    const saved = Number(localStorage.getItem("dashboardPeriod"));
    return PERIODS.find((p) => p === saved) ?? 30;
  } catch { return 30; }
}

export function savePeriod(period: number): void {
  try {
    localStorage.setItem("dashboardPeriod", String(period));
  } catch { /* хранилище недоступно: период только на эту вкладку */ }
}

// Дельта к прошлому периоду той же длины
export function delta(a: number, b: number, period: number): { trend?: "up" | "down" | null; note: string } {
  if (!b) return { note: a ? "новое за период" : "—" };
  const d = Math.round(((a - b) / b) * 100);
  // Рост в разы (+4700%) не читается — тогда разница в штуках
  if (Math.abs(d) > 300) return { trend: a > b ? "up" : "down", note: `${a > b ? "+" : ""}${a - b} к прошлым ${period} дн` };
  return { trend: d > 0 ? "up" : d < 0 ? "down" : null, note: `${d > 0 ? "+" : ""}${d}% к прошлым ${period} дн` };
}

const STEP_COLORS: Record<string, string> = { invited: "var(--ok)", interview: "var(--ok)", rejected: "var(--rej)" };

// Шаги воронки для Funnel: процент — от шага base (у отказа — от отправленных)
export function funnelRows(d: Dashboard): { label: string; value: number; base: number | null; color?: string }[] {
  const count = new Map(d.funnel.map((s) => [s.key, s.count]));
  return d.funnel.map((s) => ({ label: s.label, value: s.count, base: s.base == null ? null : count.get(s.base) ?? 0, color: STEP_COLORS[s.key] }));
}

// Дни на сервере — по Москве: подписи тоже
export const dayLabel = (t: string | number) =>
  new Date(t).toLocaleDateString("ru-RU", { day: "numeric", month: "short", timeZone: "Europe/Moscow" });

// Столбцы откликов: высота — больше из «отправлено» и «ответили»; внутри — приглашения и собеседования (ok) и отказы (rej)
export function seriesBars(d: Dashboard) {
  const week = d.series.bucket > 1;
  return {
    items: d.series.points.map((p) => ({
      total: Math.max(p.sent, p.answered),
      title: `${dayLabel(p.at)}${week ? " (неделя)" : ""}: отправлено ${p.sent}, ответов ${p.answered}, приглашений ${p.invited}, собеседований ${p.interviews}`,
      parts: [{ value: p.invited, tone: "ok" as const }, { value: Math.max(0, p.answered - p.invited), tone: "rej" as const }],
    })),
    from: d.series.points.length ? dayLabel(d.series.points[0].at) : "",
    week,
  };
}
