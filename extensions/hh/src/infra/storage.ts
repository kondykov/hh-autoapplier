// Замена GM_getValue/GM_setValue. Интерфейс позволяет подменять хранилище в тестах (DIP)
export interface KeyValueStorage {
  get<T>(key: string, fallback: T): Promise<T>;
  set<T>(key: string, value: T): Promise<void>;
  // Запись ключа из другой вкладки (#51). Свои записи не приходят: событие о них может прийти позже следующей правки
  watch(key: string, onChange: (value: unknown) => void): void;
}

// Метка записи (#167): рядом с ключом пишется «кто и какой по счёту записал», одним вызовом set — в одном событии onChanged.
// Своё эхо узнаётся по метке, а не по значению: чужая запись того же значения, что писали мы раньше, больше не отбрасывается
export const writerKey = (key: string): string => `${key}__writer`;

export class ChromeStorage implements KeyValueStorage {
  private readonly id = `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`;
  private seq = 0;

  async get<T>(key: string, fallback: T): Promise<T> {
    const res = await chrome.storage.local.get(key);
    return key in res ? (res[key] as T) : fallback;
  }

  async set<T>(key: string, value: T): Promise<void> {
    await chrome.storage.local.set({ [key]: value, [writerKey(key)]: `${this.id}:${++this.seq}` });
  }

  watch(key: string, onChange: (value: unknown) => void): void {
    chrome.storage.onChanged.addListener((changes, area) => {
      if (area !== "local" || !(key in changes)) return;
      if (isOwnWrite(this.id, changes[writerKey(key)]?.newValue)) return;
      onChange(changes[key].newValue);
    });
  }
}

export function isOwnWrite(id: string, writer: unknown): boolean {
  return typeof writer === "string" && writer.startsWith(`${id}:`);
}

type Listener = { key: string; source: MemoryStorage; onChange: (value: unknown) => void };

// В тестах: fork() — вторая вкладка над теми же данными, со своими записями и подписками
export class MemoryStorage implements KeyValueStorage {
  constructor(
    private data = new Map<string, unknown>(),
    private listeners: Listener[] = [],
  ) {}

  fork(): MemoryStorage {
    return new MemoryStorage(this.data, this.listeners);
  }

  async get<T>(key: string, fallback: T): Promise<T> {
    return this.data.has(key) ? (structuredClone(this.data.get(key)) as T) : fallback;
  }

  async set<T>(key: string, value: T): Promise<void> {
    const copy = structuredClone(value);
    this.data.set(key, copy);
    // Как у метки записи в ChromeStorage: своя запись не приходит, чужая приходит всегда, даже с прежним значением
    for (const l of this.listeners) if (l.key === key && l.source !== this) l.onChange(structuredClone(copy));
  }

  watch(key: string, onChange: (value: unknown) => void): void {
    this.listeners.push({ key, source: this, onChange });
  }
}
