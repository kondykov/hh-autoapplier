import { afterEach, describe, expect, it, vi } from "vitest";
import { ChromeStorage, MemoryStorage, writerKey } from "../src/infra/storage";

// Поддельный chrome.storage.local: одно хранилище, событие onChanged уходит всем слушателям (как всем вкладкам), только по изменившимся ключам
function fakeChrome() {
  const data: Record<string, unknown> = {};
  const listeners: ((changes: Record<string, { newValue?: unknown }>, area: string) => void)[] = [];
  const local = {
    async get(key: string) {
      return key in data ? { [key]: structuredClone(data[key]) } : {};
    },
    async set(items: Record<string, unknown>) {
      const changes: Record<string, { newValue?: unknown }> = {};
      for (const [k, v] of Object.entries(items)) {
        if (JSON.stringify(data[k]) === JSON.stringify(v)) continue;
        data[k] = structuredClone(v);
        changes[k] = { newValue: structuredClone(v) };
      }
      if (Object.keys(changes).length) for (const l of listeners) l(changes, "local");
    },
  };
  vi.stubGlobal("chrome", { storage: { local, onChanged: { addListener: (l: (typeof listeners)[number]) => listeners.push(l) } } });
  return data;
}

afterEach(() => vi.unstubAllGlobals());

describe("ChromeStorage: своё эхо по метке записи, а не по значению (#167)", () => {
  it("своя запись не приходит, чужая — приходит", async () => {
    fakeChrome();
    const a = new ChromeStorage();
    const b = new ChromeStorage();
    const seenA = vi.fn();
    const seenB = vi.fn();
    a.watch("k", seenA);
    b.watch("k", seenB);

    await a.set("k", { dryRun: true });

    expect(seenA).not.toHaveBeenCalled();
    expect(seenB).toHaveBeenCalledWith({ dryRun: true });
  });

  it("включение пробного режима в другой вкладке доходит, даже если значение совпало с прежней своей записью", async () => {
    fakeChrome();
    const queueTab = new ChromeStorage();
    const otherTab = new ChromeStorage();
    const seen = vi.fn();
    queueTab.watch("cfg", seen);

    await queueTab.set("cfg", { dryRun: true });
    await queueTab.set("cfg", { dryRun: false });
    await otherTab.set("cfg", { dryRun: true });

    expect(seen).toHaveBeenCalledTimes(1);
    expect(seen).toHaveBeenCalledWith({ dryRun: true });
  });

  it("запись без метки (другим кодом расширения) считается чужой", async () => {
    fakeChrome();
    const a = new ChromeStorage();
    const seen = vi.fn();
    a.watch("k", seen);
    await a.set("k", 1);
    await chrome.storage.local.set({ k: 2 });
    expect(seen).toHaveBeenCalledWith(2);
  });

  it("метка лежит рядом с ключом и не мешает чтению", async () => {
    const data = fakeChrome();
    const a = new ChromeStorage();
    await a.set("k", { v: 1 });
    expect(await a.get("k", null)).toEqual({ v: 1 });
    expect(typeof data[writerKey("k")]).toBe("string");
  });
});

describe("MemoryStorage: то же правило, что у ChromeStorage", () => {
  it("чужая запись прежнего своего значения приходит", async () => {
    const a = new MemoryStorage();
    const b = a.fork();
    const seen = vi.fn();
    a.watch("k", seen);
    await a.set("k", 1);
    await a.set("k", 2);
    await b.set("k", 1);
    expect(seen).toHaveBeenCalledTimes(1);
    expect(seen).toHaveBeenCalledWith(1);
  });
});
