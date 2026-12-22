// Сохранённые ответы анкет в «Кандидате» (#205)
import { nodes } from "@hh-autoapplier/ui";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { SavedAnswer } from "../src/api/types";
import { candidate } from "../src/pages/candidate";
import { session } from "../src/state";

const salary: SavedAnswer = { id: 1, question: "Зарплата?", type: "Text", options: [], answer: ["от 250 000"], confirmedAt: "2026-10-01T10:00:00Z", stale: true };
const office: SavedAnswer = { id: 2, question: "Офис?", type: "Radio", options: ["Да", "Нет"], answer: ["Нет"], confirmedAt: "2026-12-20T10:00:00Z", stale: false };
let sent: { method: string; url: string; body: unknown }[];

beforeEach(() => {
  sent = [];
  vi.stubGlobal("fetch", vi.fn(async (url: string, options: RequestInit = {}) => {
    const method = options.method ?? "GET";
    const body = options.body ? JSON.parse(String(options.body)) : undefined;
    if (method !== "GET") sent.push({ method, url, body });
    if (method === "DELETE") return new Response(null, { status: 204 });
    if (method === "PUT") return new Response(JSON.stringify({ ...salary, ...body, stale: false }));
    return new Response(JSON.stringify(url.startsWith("/api/profile/answers") ? [salary, office] : url.startsWith("/api/profile") ? { skills: [] } : []));
  }));
});

afterEach(() => {
  session.viewedUser = null;
  document.body.replaceChildren();
  vi.unstubAllGlobals();
});

const open = async () => document.body.append(...nodes(await candidate()));
const form = (id: number) => document.querySelector(`#saved-${id}`)?.closest("form");
const button = (id: number, text: string) => [...form(id)!.querySelectorAll("button")].find((b) => b.textContent === text)!;

it("устаревший ответ виден сразу и подтверждается с правкой", async () => {
  await open();
  expect(form(1)!.closest("details")!.open).toBe(true);
  expect(form(1)!.textContent).toContain("Устарел");
  document.querySelector<HTMLTextAreaElement>("#saved-1")!.value = "от 300 000";
  button(1, "Подтвердить").click();
  await vi.waitFor(() => expect(form(1)!.textContent).not.toContain("Устарел"));
  expect(sent).toEqual([{ method: "PUT", url: "/api/profile/answers/1", body: { answer: ["от 300 000"] } }]);
  expect(document.querySelector<HTMLTextAreaElement>("#saved-1")!.value).toBe("от 300 000");
});

it("«Забыть» удаляет только свой ответ", async () => {
  await open();
  button(2, "Забыть").click();
  await vi.waitFor(() => expect(form(2)).toBeFalsy());
  expect(sent).toEqual([{ method: "DELETE", url: "/api/profile/answers/2", body: undefined }]);
  expect(form(1)).toBeTruthy();
});

it("чужие ответы — только просмотр", async () => {
  session.viewedUser = "other";
  await open();
  expect(form(2)!.querySelectorAll("button")).toHaveLength(0);
  expect(document.querySelector<HTMLSelectElement>("#saved-2")!.disabled).toBe(true);
});
