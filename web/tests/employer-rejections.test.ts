// Прежние отказы работодателя на карточках вакансий и проверки (#91)
import { nodes } from "@hh-autoapplier/ui";
import { afterEach, expect, it, vi } from "vitest";
import type { Vacancy } from "../src/api/types";
import { review } from "../src/pages/review";
import { rejectionsBlock, rejectionsPill, vacancies } from "../src/pages/vacancies";
import { parseRoute } from "../src/router";

const vacancy: Vacancy = { id: "42", url: "https://hh.ru/vacancy/42", title: "Backend", company: "Acme", score: 50, status: "Review",
  employerRejections: { count: 12, lastAt: "2026-12-01T10:00:00Z", items: [
    { vacancyId: "7", title: "C# разработчик", url: "https://hh.ru/vacancy/7", resume: "dotnet", kind: "Discard", at: "2026-12-01T10:00:00Z" },
    { vacancyId: null, title: "<b>Go</b>", url: null, resume: null, kind: "Chat", at: "2026-11-01T10:00:00Z" },
  ] } };

afterEach(() => { document.body.replaceChildren(); vi.unstubAllGlobals(); });

it("метка и список: число, вид отказа, ссылка, остаток", () => {
  expect(rejectionsPill(vacancy)!.textContent).toBe("отказывал 12 раз");
  const block = rejectionsBlock(vacancy)!;
  expect(block.querySelector("summary")!.textContent).toBe("Отказы этого работодателя (12)");
  expect(block.querySelector("a")!.getAttribute("href")).toBe("https://hh.ru/vacancy/7");
  expect(block.textContent).toContain("отказ на hh.ru");
  expect(block.textContent).toContain("текстом в чате");
  expect(block.querySelector("b")).toBeNull();
  expect(block.textContent).toContain("Показаны последние 2");
});

it("без отказов ничего не показывается", () => {
  expect(rejectionsPill({ ...vacancy, employerRejections: null })).toBeNull();
  expect(rejectionsBlock({ ...vacancy, employerRejections: undefined })).toBeNull();
});

it.each([["/vacancies", vacancies], ["/review", review]] as const)("карточка в %s показывает отказы", async (url, page) => {
  vi.stubGlobal("fetch", vi.fn(async (u: string) => new Response(JSON.stringify(u.startsWith("/api/vacancies") ? [vacancy] : u.startsWith("/api/llm/providers") ? { providers: [] } : []))));
  document.body.append(...nodes(await page(parseRoute(url, "?view=all"), () => {})));
  expect(document.querySelector("article")!.textContent).toContain("отказывал 12 раз");
  expect(document.querySelector("article")!.textContent).toContain("Отказы этого работодателя (12)");
});
