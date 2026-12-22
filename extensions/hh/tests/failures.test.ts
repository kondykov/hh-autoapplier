import { beforeEach, describe, expect, it, vi } from "vitest";
import { maskLog, maskStrict, maskText, maskToken, maskUrl } from "../src/failures/mask";
import { PageFailureRecorder } from "../src/failures/recorder";
import { sanitizePage } from "../src/failures/snapshot";
import { FAILURE_TTL_MS, failureFile, failureFileName, FailureStore, MAX_FAILURES, type FailureSnapshot } from "../src/failures/store";
import { MemoryStorage, type KeyValueStorage } from "../src/infra/storage";
import { renderResponsePage } from "./fixtures/response-form";

// Выдуманный человек: ничего из этого не должно остаться в снимке
const PERSONAL = ["Аристарх", "Готовцев", "Скрынник", "aristarkh", "example.com", "912", "345-67", "Backend Software", "Acme", "Тверь", "tver",
  "deadbeefdeadbeef", "SECRET", "зарплату", "Kubernetes", "77001122"];

const clean = (text: string) => {
  for (const value of PERSONAL) expect(text.toLowerCase()).not.toContain(value.toLowerCase());
};

beforeEach(() => {
  document.body.innerHTML = "";
});

describe("вырезание личных данных (#206)", () => {
  it.each([
    ["Откликнуться", "Откликнуться"],
    ["Вы исчерпали лимит откликов", "Вы исчерпали лимит откликов"],
    ["Аристарх Готовцев, вы откликнулись", "‹2 сл.›, вы откликнулись"],
    ["Скрынник", "‹1 сл.›"],
    ["Не более 200 откликов", "Не ‹1 сл.› #откликов"],
    ["+7 (912) 345-67-89", "+#"],
    ["Почта: aristarkh@example.com", "Почта: ‹1 сл.›"],
  ])("текст «%s»", (source, expected) => {
    expect(maskText(source)).toBe(expected);
    clean(maskText(source));
  });

  it("в чате остаётся только короткая подпись целиком из слов интерфейса", () => {
    expect(maskStrict("Отправить сообщение")).toBe("Отправить сообщение");
    expect(maskStrict("Готов обсудить зарплату и вопросы")).toBe("‹5 сл.›");
  });

  it("адрес: без параметров, региона и хеша резюме, но с номером вакансии", () => {
    expect(maskUrl("https://tver.hh.ru/applicant/vacancy_response?vacancyId=123456&hhtmFrom=x&token=SECRET#a"))
      .toBe("https://регион.hh.ru/applicant/vacancy_response?vacancyId=123456&hhtmFrom=…&token=…");
    expect(maskUrl("/resume/deadbeefdeadbeef0123")).toBe("https://hh.ru/resume/#");
    expect(maskUrl("https://hh.ru/vacancy/123456")).toBe("https://hh.ru/vacancy/123456");
    expect(maskUrl("https://example.com/aristarkh")).toBe("https://другой-сайт/");
    expect(maskUrl("tel:+79123456789")).toBe("tel:‹…›");
  });

  it("служебные значения: имя остаётся, номера и хеши — нет", () => {
    expect(maskToken("chatik-open-chat-77001122")).toBe("chatik-open-chat-#");
    expect(maskToken("abc4becc-d1ff-4f16-934d-0123456789ab")).toBe("#");
    expect(maskToken("Аристарх Готовцев")).toBe("‹2 сл.›");
  });

  it("журнал: наши слова остаются, чужое — нет", () => {
    expect(maskLog('Нажата кнопка "Отправить"')).toBe('Нажата кнопка "Отправить"');
    clean(maskLog('Отклик зарегистрирован: "Senior "Acme" dev"', ['Senior "Acme" dev']));
    clean(maskLog("Резюме: Backend Software Engineer"));
    clean(maskLog("Сервер: письмо на aristarkh@example.com, +7 912 345-67-89"));
    clean(maskLog("Анкета: нет ответа на 1 вопр.: Какую зарплату хотите?"));
  });
});

describe("разметка", () => {
  it("форма: признаки и кнопки видны, значения и скрипты — нет", () => {
    renderResponsePage({ questionnaire: true, letterVisible: true, submitDisabled: true });
    document.body.insertAdjacentHTML("beforeend", `
      <header><button aria-label="Аристарх Готовцев">Аристарх</button><a href="/resume/deadbeefdeadbeef0123">Мои резюме</a></header>
      <script>var token = "SECRET"</script><template id="HH-Lux-InitialState">{"email":"aristarkh@example.com"}</template>
      <input name="phone" value="+7 912 345-67-89"><input type="hidden" name="_xsrf" value="SECRET">
      <!-- SECRET --><div style="background:url(https://example.com)" data-user="77001122" onclick="SECRET()">Acme</div>
      <div data-qa="vacancy-description">Отправьте резюме и вопросы: Kubernetes</div>
      <div id="ap-panel-host">Панель расширения SECRET</div>`);
    const letter = document.querySelector("textarea")!;
    letter.value = "Здравствуйте, меня зовут Аристарх";
    document.querySelector<HTMLInputElement>('input[value="12"]')!.checked = true;

    const html = sanitizePage(document.body);

    clean(html);
    expect(html).not.toContain("Панель");
    expect(html).toMatch(/<button id="submit" disabled="">Откликнуться<\/button>/);
    expect(html).toContain('data-qa="task-body"');
    expect(html).toMatch(/data-snap-filled="yes"/);
    expect(html.match(/data-snap-checked/g)).toHaveLength(1);
    // Описание вакансии — чужой текст целиком
    expect(html).toContain('<div data-qa="vacancy-description">‹5 сл.›</div>');
  });

  it("чат: сообщения вырезаны, поле и кнопка видны", () => {
    document.body.innerHTML = `<div data-qa="chatik-chat-message">Готов обсудить зарплату, отправить резюме</div>
      <div data-qa="chatik-message-input"><textarea data-qa="text-input">Да, Kubernetes</textarea><button data-qa="chatik-do-send-message">Отправить</button></div>`;
    const html = sanitizePage(document.body, { strict: true });
    clean(html);
    expect(html).not.toContain("резюме");
    expect(html).toContain('<button data-qa="chatik-do-send-message">Отправить</button>');
  });

  it("ряды одинаковых карточек сокращаются, на слишком длинной странице окно не теряется", () => {
    document.body.innerHTML = `${'<div data-qa="card">x</div>'.repeat(20)}${"<p><b>x</b></p>".repeat(500)}<div role="dialog"><button>Отправить</button></div>`;
    expect(sanitizePage(document.body).match(/data-qa="card"/g)).toHaveLength(8);
    const cut = sanitizePage(document.body, { limit: 2000 });
    expect(cut.length).toBeLessThan(3000);
    expect(cut).toContain("снимок обрезан");
    expect(cut).toMatch(/<div role="dialog"><button>Отправить<\/button><\/div>$/);
  });
});

describe("хранение", () => {
  const snapshot = (subject: string, at = 0): FailureSnapshot =>
    ({ id: subject + at, at, kind: "response", subject, reason: "форма <не> открылась", url: "https://hh.ru/", journal: [{ at, level: "warn", text: "<b>" }], page: {}, markup: "<body><p></p></body>" });

  it("хранятся последние, повтор той же вакансии заменяет прежний, просроченные удаляются сами", async () => {
    let now = 1000;
    const storage = new MemoryStorage();
    const store = new FailureStore(storage, () => now);
    for (let i = 0; i < MAX_FAILURES + 3; i++) await store.add(snapshot(String(i), now));
    await store.add(snapshot("5", now + 1));
    const all = await store.list();
    expect(all).toHaveLength(MAX_FAILURES);
    expect(all.filter((s) => s.subject === "5").map((s) => s.at)).toEqual([1001]);

    await store.remove(all[0].id);
    expect(await store.list()).toHaveLength(MAX_FAILURES - 1);
    now += FAILURE_TTL_MS + 1;
    expect(await store.list()).toEqual([]);
    expect(await storage.get("hh_failures", null)).toEqual([]);
  });

  it("файл: сведения экранированы, внешние загрузки запрещены", () => {
    const file = failureFile(snapshot("1"));
    expect(file).toContain("форма &lt;не&gt; открылась");
    expect(file).toContain("default-src 'none'");
    expect(file).toContain("&lt;b&gt;");
    expect(failureFileName(snapshot("1"))).toBe("hh-snapshot-1970-01-01-00-00-00-response.html");
  });
});

describe("PageFailureRecorder", () => {
  it("в хранилище попадает уже очищенное, с шагами до перезагрузки страницы", async () => {
    const storage = new MemoryStorage();
    let now = 1000;
    const url = () => "https://tver.hh.ru/applicant/vacancy_response?vacancyId=1";
    const personal = ["Разработчик Kubernetes", "Acme"];
    renderResponsePage({ current: "Backend Software Engineer" });
    const before = new PageFailureRecorder(storage, url, () => now);
    before.write("Резюме: Backend Software Engineer", "success");
    before.write('Очередь: открываю "Разработчик Kubernetes" (Acme)', "step");
    await before.keepSteps({ subject: "1", personal });

    now = 2000;
    const saved = vi.fn();
    const after = new PageFailureRecorder(storage, url, () => now, saved);
    after.write("Отклик не подтверждён", "warn");
    await after.save({ kind: "response", subject: "1", reason: "не подтверждён", personal });
    await after.save({ kind: "response", subject: "2", reason: "другая вакансия" });

    const [other, first] = await new FailureStore(storage, () => now).list();
    expect(first.journal.map((l) => l.at)).toEqual([1000, 1000, 2000]);
    expect(other.journal).toHaveLength(1);
    expect(saved).toHaveBeenLastCalledWith(2);
    clean(JSON.stringify(await storage.get("hh_failures", null)));
    clean(JSON.stringify(await storage.get("hh_failure_steps", null)));
  });

  it("хранилище переполнено — работа продолжается", async () => {
    const full = { get: async (_k: string, f: unknown) => f, set: async () => { throw new Error("QUOTA_BYTES"); }, watch: () => {} } as unknown as KeyValueStorage;
    vi.spyOn(console, "warn").mockImplementation(() => {});
    const recorder = new PageFailureRecorder(full);
    await expect(recorder.save({ kind: "chat", subject: "1", reason: "x" })).resolves.toBeUndefined();
    await expect(recorder.keepSteps({ subject: "1" })).resolves.toBeUndefined();
  });
});
