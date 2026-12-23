import { afterEach, expect, it, vi } from "vitest";
import type { NotificationSettings } from "../src/api/types";
import { notificationSettings } from "../src/pages/notifications";
import pushEvents from "../static/push-events.js?raw";

const settings: NotificationSettings = { telegram: true, push: true, quietFrom: null, quietTo: null, events: [
  { kind: "Captcha", telegram: "Sound", push: "Sound" },
  { kind: "Review", telegram: "Silent", push: "Off" },
] };

afterEach(() => { document.body.replaceChildren(); vi.unstubAllGlobals(); });

async function mount(value: NotificationSettings) {
  const fetchMock = vi.fn().mockImplementation(async (_url: string, init?: RequestInit) =>
    init?.method === "PUT" ? new Response(null, { status: 204 }) : new Response(JSON.stringify(value)));
  vi.stubGlobal("fetch", fetchMock);
  const card = await notificationSettings();
  document.body.append(card);
  return { card, selects: [...card.querySelectorAll("select")], times: [...card.querySelectorAll<HTMLInputElement>("input[type=time]")],
    quiet: card.querySelector<HTMLInputElement>("input[type=checkbox]")!,
    save: async () => {
      card.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
      await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(2));
      return JSON.parse(String(fetchMock.mock.calls[1][1].body));
    } };
}

it("сохраняет режим события отдельно для Telegram и браузера", async () => {
  const page = await mount(settings);
  expect(page.selects.map((s) => s.value)).toEqual(["Sound", "Sound", "Silent", "Off"]);
  page.selects[1].value = "Off";
  expect(await page.save()).toEqual({ quietFrom: null, quietTo: null, events: [
    { kind: "Captcha", telegram: "Sound", push: "Off" }, { kind: "Review", telegram: "Silent", push: "Off" }] });
});

it("тихие часы: время доступно, когда они включены", async () => {
  const page = await mount(settings);
  expect(page.times.every((t) => t.disabled)).toBe(true);
  page.quiet.checked = true;
  page.quiet.dispatchEvent(new Event("change"));
  expect(page.times.every((t) => !t.disabled)).toBe(true);
  page.times[0].value = "22:30";
  expect(await page.save()).toMatchObject({ quietFrom: "22:30", quietTo: "08:00" });
});

it("канала нет на сервере — нет столбца, но его режим не теряется", async () => {
  const page = await mount({ ...settings, push: false });
  expect(page.selects).toHaveLength(2);
  expect((await page.save()).events[1]).toEqual({ kind: "Review", telegram: "Silent", push: "Off" });
});

it("ничего не настроено на сервере — объяснение вместо формы", async () => {
  const page = await mount({ ...settings, telegram: false, push: false });
  expect(page.selects).toHaveLength(0);
  expect(page.card.textContent).toContain("не настроены");
});

it("пуш без звука показывается молча", () => {
  const handlers: Record<string, (event: unknown) => void> = {};
  const showNotification = vi.fn();
  new Function("self", pushEvents)({ registration: { showNotification },
    addEventListener: (name: string, handler: (event: unknown) => void) => { handlers[name] = handler; } });
  const push = (payload: unknown) => handlers.push({ data: { json: () => payload }, waitUntil: () => {} });
  push({ title: "t", body: "b", path: "/llm", silent: true });
  push({ title: "t", body: "b", path: "/llm" });
  expect(showNotification.mock.calls.map(([, options]) => options.silent)).toEqual([true, false]);
});
