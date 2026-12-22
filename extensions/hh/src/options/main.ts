import { COLLECT_STATUS, type CollectStatus } from "../background/chat-collector";
import { BackendClient, runtimeSender } from "../api/client";
import { fetchLink } from "../api/server-link";
import { serverOriginPattern } from "../api/transport";
import { API_VERSION } from "../api/version";
import { loadConfig, saveConfig, type AppConfig, type ServerSettings } from "../core/config";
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
  for (const key of ["url", "importSearch", "dailyLimit", "queueRunLimit", "rejectionReply", "letter", "panelMode"] as const)
    input(key).value = form[key];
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

async function init() {
  $("meta").textContent = `расширение ${VERSION} · контракт API ${API_VERSION}`;
  const config = await loadConfig(storage);
  fill(config);
  await renderAccess(config.server.url);
  void checkLink(config.server);
  void renderCollect();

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
