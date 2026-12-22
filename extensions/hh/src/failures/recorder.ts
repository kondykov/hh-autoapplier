import { SELECTORS } from "../core/selectors";
import { detectPageType } from "../dom/page-type";
import { normalizeText, qsa } from "../dom/query";
import type { LogLevel, LogSink } from "../infra/logger";
import type { KeyValueStorage } from "../infra/storage";
import { VERSION } from "../shared/build-info";
import { maskLog, maskUrl } from "./mask";
import { sanitizePage } from "./snapshot";
import { FailureStore, type FailureSnapshot, type JournalLine } from "./store";

const JOURNAL_LINES = 30;
const BEFORE_RELOAD = "hh_failure_steps";
// Дольше страница после «Отправить» не загружается: это шаги прошлой попытки
const RELOAD_MS = 5 * 60_000;

export interface FailureInfo {
  kind: FailureSnapshot["kind"];
  // Номер вакансии или чата
  subject: string;
  reason: string;
  // Известные строки, которых не должно быть в журнале: вакансия, компания, резюме
  personal?: (string | null | undefined)[];
}

export interface FailureRecorder {
  save(info: FailureInfo): Promise<void>;
  // Перед «Отправить» страница может смениться: её шаги дождутся снимка следующей страницы
  keepSteps(info: Pick<FailureInfo, "subject" | "personal">): Promise<void>;
}

// Снимает страницу при сбое (#206). Очистка — до записи; ошибка снимка работу не останавливает
export class PageFailureRecorder implements FailureRecorder, LogSink {
  private lines: JournalLine[] = [];

  private readonly store: FailureStore;

  constructor(
    private storage: KeyValueStorage,
    private url: () => string = () => location.href,
    private now: () => number = Date.now,
    // Сколько снимков стало — для панели
    private onSaved: (count: number) => void = () => {},
  ) {
    this.store = new FailureStore(storage, now);
  }

  write(text: string, level: LogLevel): void {
    this.lines = [...this.lines, { at: this.now(), level, text }].slice(-JOURNAL_LINES);
  }

  async save(info: FailureInfo): Promise<void> {
    try {
      const at = this.now();
      const personal = this.personal(info);
      const before = await this.storage.get<{ subject: string; journal: JournalLine[] } | null>(BEFORE_RELOAD, null);
      // Шаги этой же страницы уже есть в журнале — не повторять
      const earlier = before?.subject === info.subject ? before.journal.filter((l) => at - l.at < RELOAD_MS && l.at < (this.lines[0]?.at ?? at)) : [];
      await this.store.add({
        id: `${at.toString(36)}-${Math.random().toString(36).slice(2, 8)}`,
        at,
        kind: info.kind,
        subject: info.subject,
        reason: maskLog(info.reason, personal),
        url: maskUrl(this.url()),
        journal: [...earlier, ...this.masked(personal)],
        page: {
          расширение: VERSION,
          "вкладка видна": document.visibilityState === "visible" ? "да" : "нет",
          загрузка: document.readyState,
          окно: `${innerWidth}×${innerHeight}`,
        },
        markup: sanitizePage(document.body, { strict: info.kind === "chat" || detectPageType(this.url()) === "chat" }),
      });
      this.onSaved((await this.store.list()).length);
    } catch (e) {
      console.warn("[HH-AutoApply] Снимок страницы не сохранён:", e);
    }
  }

  async keepSteps(info: Pick<FailureInfo, "subject" | "personal">): Promise<void> {
    await this.storage.set(BEFORE_RELOAD, { subject: info.subject, journal: this.masked(this.personal(info)) }).catch(() => undefined);
  }

  // Названия резюме в журнал попадают и со страницы — из списка выбора
  private personal(info: Pick<FailureInfo, "personal">): string[] {
    const onPage = qsa(`${SELECTORS.resumeTitle}, ${SELECTORS.resumeOption}`).map((el) => normalizeText(el.textContent));
    return [...(info.personal ?? []), ...onPage].filter((v): v is string => !!v);
  }

  private masked(personal: string[]): JournalLine[] {
    return this.lines.map((line) => ({ ...line, text: maskLog(line.text, personal) }));
  }
}
