import { COLLECT_STATUS, type CollectStatus } from "../background/chat-collector";
import { BackendClient, runtimeSender } from "../api/client";
import { fetchLink } from "../api/server-link";
import { serverOriginPattern } from "../api/transport";
import { API_VERSION } from "../api/version";
import { loadConfig, saveConfig, type AppConfig, type ServerSettings } from "../core/config";
import { ACCENTS, Button, el, isAccent, setAccent } from "@hh-autoapplier/ui";
import { FAILURES_KEY, failureFile, failureFileName, FailureStore, type FailureSnapshot } from "../failures/store";
import { ChromeStorage } from "../infra/storage";
import { VERSION } from "../shared/build-info";
import { mountKit } from "../shared/kit";
import { applyForm, draftServer, hasChanges, maskToken, toForm, type FormField, type SettingsForm } from "./form";
import OPTIONS_CSS from "./options.css";

// Страница настроек расширения (#101, #123): сервер и токен, поиск для выдачи, лимиты, тексты, вид панели;
// разрешение на адрес backend в домашней сети — chrome.permissions.request требует нажатия на странице расширения
// Вид — UI kit (#129): токены, поля, кнопки, карточка и тема по системе; options.css — только раскладка страницы
mountKit(document, OPTIONS_CSS);

const $ = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;
const input = (id: FormField) => $<HTMLInputElement>(id);

const storage = new ChromeStorage();

function show(id: string, text: string, kind: "ok" | "warn" | "err" | "" = "") {
  const el = $(id);
  el.textContent = text;
  el.className = `status ${kind}`;
}

function fill(config: AppConfig) {
  const form = toForm(config);
  for (const key of ["url", "importSearch", "dailyLimit", "queueRunLimit", "rejectionReply", "letter", "panelMode", "accent"] as const)
    input(key).value = form[key];
  setAccent(document.documentElement, config.accent);
  input("thanksOnReject").checked = form.thanksOnReject;
  input("sendApprovedReplies").checked = form.sendApprovedReplies;
  input("autoChatSync").checked = form.autoChatSync;
  input("apiKey").value = "";
  input("apiKey").placeholder = config.server.apiKey ? `сохранён: ${maskToken(config.server.apiKey)} — введите новый, чтобы заменить` : "не задан";
}

function read(): SettingsForm {
  return {
    url: input("url").value,
    apiKey: input("apiKey").value,
    importSearch: input("importSearch").value,
    dailyLimit: input("dailyLimit").value,
    queueRunLimit: input("queueRunLimit").value,
    rejectionReply: input("rejectionReply").value,
    thanksOnReject: input("thanksOnReject").checked,
    sendApprovedReplies: input("sendApprovedReplies").checked,
    autoChatSync: input("autoChatSync").checked,
    letter: input("letter").value,
    panelMode: input("panelMode").value,
    accent: input("accent").value,
  };
}

function showErrors(errors: Partial<Record<FormField, string>>) {
  for (const el of Array.from(document.querySelectorAll<HTMLElement>("[data-error]")))
    el.textContent = errors[el.dataset.error as FormField] ?? "";
}

// Разрешение на адрес сервера (#101)
async function renderAccess(url: string) {
  const button = $<HTMLButtonElement>("grant");
  const pattern = serverOriginPattern(url);
  if (!pattern) {
    button.disabled = true;
    show("access", "Сначала укажите адрес, начинающийся с http:// или https://", "warn");
    return;
  }
  const granted = await chrome.permissions.contains({ origins: [pattern] });
  button.disabled = granted;
  if (granted) show("access", `Доступ к ${pattern.replace("/*", "")} разрешён.`, "ok");
  else show("access", `Нет доступа к ${pattern.replace("/*", "")} — нажмите «Разрешить доступ».`, "warn");
  button.onclick = async () => {
    const ok = await chrome.permissions.request({ origins: [pattern] }).catch(() => false);
    if (ok) await renderAccess(url);
    else show("access", "Chrome не дал разрешение: попробуйте ещё раз и нажмите «Разрешить» в окне Chrome.", "err");
  };
}

let checks = 0;

// Проверяется введённое, а не сохранённое (#193); адрес — в тексте ошибки, чтобы было видно, куда шёл запрос
async function checkLink(server: ServerSettings) {
  const check = ++checks;
  show("link", `проверяю ${server.url}…`);
  const { link } = await fetchLink(new BackendClient((request) => runtimeSender({ ...request, server })), true);
  // Пока ждали ответа, начали другую проверку: её результат важнее
  if (check !== checks) return;
  if (link.state === "ok") show("link", `на связи, ${link.label}`, "ok");
  else show("link", `${server.url || "адрес не указан"} — ${link.detail}`, link.state === "warn" ? "warn" : "err");
}

// Автосбор идёт в фоне: сбой виден только здесь
async function renderCollect() {
  const last = await storage.get<CollectStatus | null>(COLLECT_STATUS, null);
  if (!last) return show("collect", "Автоматического сбора ещё не было.");
  const at = new Date(last.at).toLocaleString("ru-RU", { dateStyle: "short", timeStyle: "short" });
  show("collect", last.error ? `Последний сбор ${at} не удался: ${last.error}` : `Последний сбор ${at}, новых сообщений: ${last.newMessages ?? 0}.`, last.error ? "warn" : "ok");
}

// Снимки страниц при сбоях (#206): скачать или удалить. Файл собирается здесь же, на сервер ничего не уходит
const failures = new FailureStore(storage);

async function renderFailures() {
  const all = await failures.list();
  const button = (text: string, action: () => void) => {
    const b = Button(text);
    b.type = "button";
    b.onclick = action;
    return b;
  };
  $("failures-list").replaceChildren(...(all.length ? all.map((s) => el("div", { className: "failure" },
    el("div", {}, s.reason, el("small", {
      textContent: `${new Date(s.at).toLocaleString("ru-RU", { dateStyle: "short", timeStyle: "short" })} · ${s.kind === "chat" ? "чат" : "вакансия"} ${s.subject}`,
    })),
    button("Скачать", () => download(s)),
    button("Удалить", () => void failures.remove(s.id).then(renderFailures)),
  )) : [el("small", { className: "hint", textContent: "Снимков нет." })]));
  $("failures-clear").hidden = all.length < 2;
}

function download(s: FailureSnapshot) {
  const url = URL.createObjectURL(new Blob([failureFile(s)], { type: "text/html" }));
  el("a", { href: url, download: failureFileName(s) }).click();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}

async function init() {
  $("meta").textContent = `расширение ${VERSION} · контракт API ${API_VERSION}`;
  $("accent").append(...ACCENTS.map((a) => el("option", { value: a.value, textContent: a.label })));
  // Цвет виден сразу, запоминается по «Сохранить»
  $("accent").onchange = () => { const { value } = input("accent"); if (isAccent(value)) setAccent(document.documentElement, value); };
  const config = await loadConfig(storage);
  fill(config);
  await renderAccess(config.server.url);
  void checkLink(config.server);
  void renderCollect();
  void renderFailures();
  storage.watch(FAILURES_KEY, () => void renderFailures());
  $("failures-clear").onclick = () => void failures.clear().then(renderFailures);

  // Сохранённое на момент открытия или последнего сохранения — с ним сравнивается форма
  let saved = config;
  const markChanges = () => {
    if (hasChanges(saved, read())) show("status", "Есть несохранённые изменения", "warn");
    else show("status", "");
  };
  $("form").addEventListener("input", markChanges);

  $<HTMLFormElement>("form").onsubmit = async (event) => {
    event.preventDefault();
    // Поверх свежего конфига: пробный режим могли переключить в панели, пока страница открыта
    const result = applyForm(await loadConfig(storage), read());
    if (!result.ok) {
      showErrors(result.errors);
      show("status", "Не сохранено — исправьте поля", "err");
      return;
    }
    showErrors({});
    await saveConfig(storage, result.config);
    saved = result.config;
    fill(result.config);
    show("status", "Сохранено", "ok");
    await renderAccess(result.config.server.url);
    void checkLink(result.config.server);
  };
  $("check").onclick = () => void checkLink(draftServer(saved, read()));
  input("url").oninput = () => void renderAccess(input("url").value.trim());
}

void init();
