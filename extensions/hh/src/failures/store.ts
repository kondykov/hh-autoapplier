import type { KeyValueStorage } from "../infra/storage";

// Снимки сбоев (#206) лежат в расширении, а не на сервере: файл нужен человеку на этом же компьютере, снимок страницы
// с перепиской никуда не уходит, и он сохраняется, даже если сервер недоступен
export const FAILURES_KEY = "hh_failures";

// Старше двух недель и сверх десяти последних — удаляются сами. Десять по ~300 КБ укладываются в 10 МБ chrome.storage.local
export const MAX_FAILURES = 10;
export const FAILURE_TTL_MS = 14 * 24 * 60 * 60_000;

export interface JournalLine {
  at: number;
  level: string;
  text: string;
}

export interface FailureSnapshot {
  id: string;
  at: number;
  // Что делали: отклик или чат
  kind: "response" | "chat";
  reason: string;
  // О чём снимок: повторный сбой того же заменяет прежний
  subject: string;
  // Уже очищенные: сырая страница в хранилище не попадает
  url: string;
  journal: JournalLine[];
  page: Record<string, string>;
  markup: string;
}

export class FailureStore {
  constructor(private storage: KeyValueStorage, private now: () => number = Date.now) {}

  // Новые сверху; просроченные удаляются и из хранилища
  async list(): Promise<FailureSnapshot[]> {
    const saved = await this.storage.get<FailureSnapshot[]>(FAILURES_KEY, []);
    const kept = this.fresh(saved);
    if (kept.length !== saved.length) await this.storage.set(FAILURES_KEY, kept);
    return kept;
  }

  // Две вкладки, упавшие в один миг, могут потерять один из снимков: для разбора это не страшно
  async add(snapshot: FailureSnapshot): Promise<void> {
    const others = (await this.storage.get<FailureSnapshot[]>(FAILURES_KEY, []))
      .filter((s) => s.subject !== snapshot.subject || s.kind !== snapshot.kind);
    await this.storage.set(FAILURES_KEY, this.fresh([snapshot, ...others]));
  }

  async remove(id: string): Promise<void> {
    await this.storage.set(FAILURES_KEY, (await this.list()).filter((s) => s.id !== id));
  }

  clear(): Promise<void> {
    return this.storage.set(FAILURES_KEY, []);
  }

  private fresh(all: FailureSnapshot[]): FailureSnapshot[] {
    return all.filter((s) => this.now() - s.at < FAILURE_TTL_MS).slice(0, MAX_FAILURES);
  }
}

const escape = (s: string) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

export const failureFileName = (s: FailureSnapshot): string =>
  `hh-snapshot-${new Date(s.at).toISOString().slice(0, 19).replace(/[:T]/g, "-")}-${s.kind}.html`;

// Один файл: сверху сведения и журнал, ниже разметка. Открывается в браузере, сам никуда не ходит
export function failureFile(s: FailureSnapshot): string {
  const facts = { время: new Date(s.at).toISOString(), причина: s.reason, адрес: s.url, ...s.page };
  const head = Object.entries(facts).map(([k, v]) => `${k}: ${v}`);
  const journal = s.journal.map((l) => `${new Date(l.at).toISOString().slice(11, 19)} ${l.level.padEnd(7)} ${l.text}`);
  return `<!doctype html>
<html lang="ru"><head><meta charset="utf-8"><meta http-equiv="Content-Security-Policy" content="default-src 'none'"><title>Снимок сбоя hh.ru</title></head>
<body>
<pre id="snapshot-info">${escape([...head, "", "Журнал:", ...journal].join("\n"))}</pre>
<hr>
${s.markup.replace(/^<body/, "<div").replace(/<\/body>$/, "</div>")}
</body></html>
`;
}
