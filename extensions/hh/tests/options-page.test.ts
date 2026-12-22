import { beforeEach, describe, expect, it, vi } from "vitest";
import { serverFor, type ApiRequest } from "../src/api/transport";
import { DEFAULT_CONFIG } from "../src/core/config";
import html from "../src/options/options.html?raw";
import { draftServer, hasChanges, toForm } from "../src/options/form";

// Стили и иконки kit: head документа в happy-dom их не принимает, проверяется не вид страницы
vi.mock("../src/shared/kit", () => ({ mountKit: () => undefined }));

const SAVED = { ...DEFAULT_CONFIG, server: { url: "http://127.0.0.1:8080", apiKey: "saved-token" } };

describe("проверка связи введённым адресом (#193)", () => {
  it("draftServer берёт введённое, пустой токен — сохранённый", () => {
    expect(draftServer(SAVED, { url: " http://192.168.0.104:8080/ ", apiKey: "" })).toEqual({ url: "http://192.168.0.104:8080", apiKey: "saved-token" });
    expect(draftServer(SAVED, { url: "http://a", apiKey: " new " }).apiKey).toBe("new");
  });

  it("hasChanges видит любое поле, в том числе токен", () => {
    expect(hasChanges(SAVED, toForm(SAVED))).toBe(false);
    expect(hasChanges(SAVED, { ...toForm(SAVED), url: "http://other" })).toBe(true);
    expect(hasChanges(SAVED, { ...toForm(SAVED), apiKey: "new" })).toBe(true);
  });

  it("чужой адрес принимается только от страницы расширения", () => {
    const request: ApiRequest = { type: "hh-api", path: "/api/version", server: { url: "http://evil", apiKey: "" } };
    expect(serverFor(request, SAVED.server, false)).toEqual(SAVED.server);
    expect(serverFor(request, SAVED.server, true).url).toBe("http://evil");
    expect(serverFor({ type: "hh-api", path: "/x" }, SAVED.server, true)).toEqual(SAVED.server);
  });
});

describe("страница настроек", () => {
  const sent: ApiRequest[] = [];

  beforeEach(async () => {
    sent.length = 0;
    vi.resetModules();
    document.body.innerHTML = /<body>([\s\S]*)<script/.exec(html)![1];
    vi.stubGlobal("chrome", {
      storage: {
        local: { get: async () => ({}), set: async () => undefined },
        onChanged: { addListener: () => undefined },
      },
      permissions: { contains: async () => true, request: async () => true },
      runtime: {
        sendMessage: async (request: ApiRequest) => {
          sent.push(request);
          return { status: 0, body: "", error: "Failed to fetch" };
        },
      },
    });
    await import("../src/options/main");
    await vi.waitFor(() => expect(sent).toHaveLength(1));
  });

  it("«Проверить связь» идёт на введённый, но не сохранённый адрес и называет его в ошибке", async () => {
    const url = document.getElementById("url") as HTMLInputElement;
    url.value = "http://192.168.0.104:8080";
    url.dispatchEvent(new Event("input", { bubbles: true }));
    expect(document.getElementById("status")!.textContent).toBe("Есть несохранённые изменения");

    document.getElementById("check")!.click();
    await vi.waitFor(() => expect(document.getElementById("link")!.textContent).toContain("http://192.168.0.104:8080 — "));
    expect(sent.at(-1)!.server?.url).toBe("http://192.168.0.104:8080");
  });
});
