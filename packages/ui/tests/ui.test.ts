/// <reference types="vite/client" />
import { afterEach, describe, expect, it, vi } from "vitest";
import { ACCENTS, Button, Card, Bars, Checks, el, Facts, Funnel, Meta, safeUrl, SplitRow, SplitView, StackTable, Strong, Toast } from "../src/ui";
import TOKENS from "../src/tokens.css?raw";
import KIT from "../src/ui.ts?raw";

afterEach(() => {
  document.body.replaceChildren();
  vi.useRealTimers();
});

describe("el и safeUrl", () => {
  it("данные — только текстом", () => {
    const node = el("div", {}, "<img src=x onerror=alert(1)>", 5, null, false, ["a", ["b"]]);
    expect(node.querySelector("img")).toBeNull();
    expect(node.textContent).toBe("<img src=x onerror=alert(1)>5ab");
  });

  it("ссылки — только http(s)", () => {
    expect(safeUrl("javascript:alert(1)")).toBe("#");
    expect(safeUrl("не адрес")).toBe("#");
    expect(safeUrl("https://hh.ru/vacancy/1")).toBe("https://hh.ru/vacancy/1");
    const card = Card({ title: "Вакансия", href: "javascript:alert(1)" });
    expect(card.querySelector("a")?.getAttribute("href")).toBe("#");
  });
});

describe("StackTable", () => {
  it("подпись поля в каждой ячейке — для карточек на телефоне; числа — справа", () => {
    const table = StackTable([{ title: "Поиск" }, { title: "Собрано", num: true }], [["dotnet", 20], ["backend", 0]]);
    const cells = [...table.querySelectorAll("tbody td")];
    expect(cells.map((td) => td.getAttribute("data-label"))).toEqual(["Поиск", "Собрано", "Поиск", "Собрано"]);
    expect(cells.map((td) => td.textContent)).toEqual(["dotnet", "20", "backend", "0"]);
    expect(table.querySelector("th.n")?.textContent).toBe("Собрано");
    expect(cells[1].className).toBe("n");
  });

  it("пустая ячейка и узел", () => {
    const table = StackTable([{ title: "" }, { title: "Действие" }], [[null, Button("Отозвать")]]);
    const [empty, action] = table.querySelectorAll("td");
    expect(empty.childNodes).toHaveLength(0);
    expect(action.querySelector("button")?.textContent).toBe("Отозвать");
  });
});

describe("Toast", () => {
  it("«Отменить» вызывается один раз и закрывает тост", async () => {
    const undo = vi.fn();
    const toast = Toast("Вакансия скрыта", { undo, timeout: 0 });
    expect(document.querySelector(".toasts")?.contains(toast)).toBe(true);
    const button = [...toast.querySelectorAll("button")].find((b) => b.textContent === "Отменить");
    button?.click();
    await Promise.resolve();
    expect(undo).toHaveBeenCalledTimes(1);
    expect(toast.isConnected).toBe(false);
  });

  it("без отмены — только «Закрыть»; закрывается сам по таймеру", () => {
    vi.useFakeTimers();
    const toast = Toast("Сохранено", { tone: "ok", timeout: 1000 });
    expect(toast.className).toBe("toast ok");
    expect(toast.querySelectorAll("button")).toHaveLength(1);
    vi.advanceTimersByTime(1000);
    expect(toast.isConnected).toBe(false);
  });

  it("контейнер один на root", () => {
    Toast("1", { timeout: 0 });
    Toast("2", { timeout: 0 });
    expect(document.querySelectorAll(".toasts")).toHaveLength(1);
    expect(document.querySelectorAll(".toast")).toHaveLength(2);
  });
});

describe("Button", () => {
  it("занята, пока идёт действие", async () => {
    let finish!: () => void;
    const b = Button("Сохранить", { onClick: () => new Promise<void>((r) => (finish = r)) });
    b.click();
    expect(b.disabled).toBe(true);
    expect(b.getAttribute("aria-busy")).toBe("true");
    finish();
    await new Promise((r) => setTimeout(r));
    expect(b.disabled).toBe(false);
  });
});

// UI kit общий для веба и всех расширений (#129, #131): своего состояния и чужого кода в нём нет
describe("Граница UI kit", () => {
  it("ничего не импортирует: в нём нет кода приложений", () => {
    expect(KIT.length).toBeGreaterThan(0);
    expect(KIT).not.toMatch(/^\s*import\s/m);
  });
});

describe("Checks", () => {
  it("группа флажков: подпись группы и текст у каждого флажка", () => {
    const input = el("input", { type: "checkbox" });
    const group = el("div", {}, Checks("Сайты", [["hh.ru", input], ["Хабр Карьера", el("input", { type: "checkbox" })]]));
    expect(group.textContent).toContain("Сайты");
    expect([...group.querySelectorAll("label")].map((l) => l.textContent)).toEqual(["hh.ru", "Хабр Карьера"]);
    expect(input.closest("label")?.textContent).toBe("hh.ru");
  });
});

describe("Палитра", () => {
  const pairs = (css: string) => Object.fromEntries([...css.matchAll(/--([\w-]+): (#[0-9a-f]{6})/g)].map((c) => [c[1], c[2]]));
  // Главные цвета (#222): блоки с --l-accent; чего в блоке нет — из бордового
  const accents = [...TOKENS.matchAll(/\{([^{}]*--l-accent:[^{}]*)\}/g)].map((m) => pairs(m[1]));
  const bases = [...TOKENS.matchAll(/\{([^{}]*--bg:[^{}]*)\}/g)].map((m) => ({ side: m[1].includes("var(--l-accent)") ? "l" : "d", ...pairs(m[1]) }) as Record<string, string>);
  const themes = bases.flatMap((base) => accents.map((own) => {
    const all: Record<string, string> = { ...accents[0], ...own };
    return { ...base, ...Object.fromEntries(["accent", "on-accent", "accent-soft", "src-habr"].map((k) => [k, all[`${base.side}-${k}`]])) } as Record<string, string>;
  }));
  const luminance = (hex: string) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)
    .map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4)).reduce((sum, v, i) => sum + v * [0.2126, 0.7152, 0.0722][i], 0);
  const contrast = (a: string, b: string) => {
    const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
    return (hi + 0.05) / (lo + 0.05);
  };

  it("текст — от 4,5:1, рамка поля, полоса и точки источников — от 3:1, в обеих темах", () => {
    expect(accents).toHaveLength(ACCENTS.length);
    expect(themes).toHaveLength(3 * ACCENTS.length);
    for (const t of themes) {
      for (const text of ["text", "muted", "accent", "ok", "bad", "warn"]) expect(contrast(t[text], t.card2), text).toBeGreaterThanOrEqual(4.5);
      expect(contrast(t["on-accent"], t.accent)).toBeGreaterThanOrEqual(4.5);
      expect(contrast(t.accent, t["accent-soft"])).toBeGreaterThanOrEqual(4);
      expect(contrast(t.warn, t["warn-bg"])).toBeGreaterThanOrEqual(4.5);
      for (const mark of ["field", "step", "src-hh", "src-habr", "src-getmatch", "src-other"]) expect(contrast(t[mark], t.card), mark).toBeGreaterThanOrEqual(3);
    }
  });

  it("ошибка отличается от любого главного цвета: расстояние в Oklab от 0,12", () => {
    const lab = (hex: string) => {
      const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255).map((v) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4));
      const [l, m, s] = [0.41222 * r + 0.53633 * g + 0.05145 * b, 0.2119 * r + 0.6807 * g + 0.1074 * b, 0.0883 * r + 0.28172 * g + 0.62998 * b].map(Math.cbrt);
      return [0.21045 * l + 0.79362 * m - 0.00407 * s, 1.978 * l - 2.42859 * m + 0.45059 * s, 0.0259 * l + 0.78277 * m - 0.80868 * s];
    };
    for (const t of themes) expect(Math.hypot(...lab(t.accent).map((v, i) => v - lab(t.bad)[i])), `${t.side} ${t.accent}`).toBeGreaterThanOrEqual(0.12);
  });

  it("обычный шаг воронки — без своего цвета, отказ в столбцах — bad", () => {
    const funnel = Funnel([{ label: "Собрано", value: 10, base: null }, { label: "Отказ", value: 2, base: 10, color: "var(--bad)" }]);
    expect([...funnel.querySelectorAll("s")].map((s) => s.getAttribute("style")?.includes("--bad"))).toEqual([false, true]);
    expect(Bars([{ total: 2, parts: [{ value: 1, tone: "ok" }, { value: 1, tone: "bad" }] }]).querySelector("u.bad")).not.toBeNull();
  });

  it("Facts: пустые значения и пустой список пропускаются", () => {
    const facts = Facts([["Формат", "Удалённо"], ["Опыт", null], null, ["Откликов", "5 → 7", "было и стало"]])!;
    expect([...facts.querySelectorAll("dt")].map((dt) => dt.textContent)).toEqual(["Формат", "Откликов"]);
    expect(Facts([["Опыт", null]])).toBeNull();
  });

  it("SplitView: ↓ открывает соседнюю строку, Ctrl+клик остаётся ссылкой", () => {
    const picked: string[] = [];
    const rows = el("div", {}, ...["a", "b"].map((id) => SplitRow({ href: `#${id}`, title: id, onSelect: () => picked.push(id) })));
    const onBack = vi.fn();
    document.body.append(SplitView(rows, el("div"), { label: "Список", back: "Назад", onBack }));
    const [a, b] = rows.querySelectorAll("a");
    a.focus();
    a.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true, cancelable: true }));
    expect(picked).toEqual(["b"]);
    expect(document.activeElement).toBe(b);
    const click = new MouseEvent("click", { ctrlKey: true, bubbles: true, cancelable: true });
    a.dispatchEvent(click);
    expect([click.defaultPrevented, picked.length]).toEqual([false, 1]);
    document.querySelector<HTMLButtonElement>(".split-back")!.click();
    expect(onBack).toHaveBeenCalledOnce();
  });

  it("Meta: Strong внутри строки, пустые части пропускаются", () => {
    const meta = Meta(["Acme", null, "", Strong("балл 71"), false, "Удалённо"])!;
    expect(meta.textContent).toBe("Acme · балл 71 · Удалённо");
    expect(meta.querySelector("b")?.textContent).toBe("балл 71");
  });
});
