// Раздел «Организации» (#189): разбор досье на разделы, адреса, карточка компании
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Organization, Organizations } from "../src/api/types";
import { companyLink, organizationPath, organizations, sections } from "../src/pages/organizations";
import { parseRoute } from "../src/router";
import { app, session } from "../src/state";
import { nodes } from "@hh-autoapplier/ui";

const reply = (body: unknown) => new Response(JSON.stringify(body), { status: 200 });
const profile = { text: "## Кратко\n<b>Acme</b> делает CRM.\n## Отзывы сотрудников\nне нашёл", sources: [{ title: "a.example", url: "https://a.example/" }],
  suggestionsHtml: "<script>1</script><a href='https://google.com'>acme</a>", model: "gemini-test", researchedAt: "2026-12-22T00:00:00Z" };
const acme: Organization = { name: "Acme & Co", configured: true, engine: "own", profile, vacancies: [{ id: "1", title: "C#", url: "https://hh.ru/vacancy/1", area: "Москва", status: "Queued" }] };

async function open(url: string, body: unknown): Promise<HTMLElement> {
  vi.stubGlobal("fetch", vi.fn(async () => reply(body)));
  const [pathname, search] = url.split("?");
  const box = document.createElement("div");
  box.append(...nodes(await organizations(parseRoute(pathname, search))));
  return box;
}

afterEach(() => {
  vi.unstubAllGlobals();
  session.viewedUser = null;
});

describe("sections", () => {
  it("делит по заголовкам, вступление — без названия, слова не меняются", () => {
    expect(sections("вступление\n## **Кратко:**\nодин\n\nдва\n### Отзывы\nтри")).toEqual([
      { title: null, text: "вступление" }, { title: "Кратко", text: "один\n\nдва" }, { title: "Отзывы", text: "три" }]);
  });
});

describe("organizations", () => {
  it("название в адресе кодируется", () => {
    expect(organizationPath("Acme & Co")).toBe("/organizations?name=Acme+%26+Co");
  });

  it("список: ссылки, досье, приглашение открыть неизвестную компанию", async () => {
    const data: Organizations = { configured: true, engine: "google", model: "gemini-test", usedToday: 2, dailyLimit: 20, total: 1,
      items: [{ name: "Acme", vacancies: 3, applied: 1, lastSeenAt: null, researchedAt: null }] };
    const box = await open("/organizations?q=ac", data);
    const links = [...box.querySelectorAll("a")].map((a) => a.getAttribute("href"));
    expect(links).toEqual(["/organizations?name=ac", "/organizations?name=Acme"]);
    expect(box.textContent).toContain("досье сегодня: 2 из 20");
  });

  it("досье: текст — только текстом, подсказки Google — в изолированном фрейме без скриптов", async () => {
    const box = await open(organizationPath(acme.name), acme);
    expect(box.querySelector("b")).toBeNull();
    expect(box.textContent).toContain("<b>Acme</b> делает CRM.");
    const frame = box.querySelector("iframe")!;
    expect(String(frame.sandbox)).not.toContain("allow-scripts");
    expect(String(frame.sandbox)).not.toContain("allow-same-origin");
    expect(frame.srcdoc).toContain("acme");
    expect([...box.querySelectorAll("a")].some((a) => a.getAttribute("href") === "https://a.example/")).toBe(true);
  });

  it("«Собрать досье» отправляет название и перерисовывает раздел", async () => {
    const box = await open(organizationPath(acme.name), { ...acme, profile: null });
    const render = vi.spyOn(app, "render").mockResolvedValue();
    const send = vi.fn(async (_url: string, _init: RequestInit) => reply(profile));
    vi.stubGlobal("fetch", send);
    [...box.querySelectorAll("button")].find((b) => b.textContent === "Собрать досье")!.click();
    await vi.waitFor(() => expect(render).toHaveBeenCalled());
    expect(send.mock.calls[0][0]).toBe("/api/organizations/research");
    expect(JSON.parse(String(send.mock.calls[0][1].body))).toEqual({ name: "Acme & Co" });
  });

  it("чужие данные: досье и ссылки нет, запросов нет", async () => {
    session.viewedUser = "other";
    const box = await open("/organizations", {});
    expect(fetch).not.toHaveBeenCalled();
    expect(box.textContent).toContain("не показываются");
    expect(companyLink("Acme")).toBeNull();
  });
});
