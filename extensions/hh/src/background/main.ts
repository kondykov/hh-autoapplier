import { executeApiRequest, isApiRequest, serverFor, type ApiResponse } from "../api/transport";
import { loadConfig } from "../core/config";
import { FailureStore } from "../failures/store";
import { ChromeStorage } from "../infra/storage";
import { isTabRequest, type TabResponse } from "../infra/tab";
import { isPanelBackgroundRequest } from "../shared/panel/protocol";
import { BackendClient } from "../api/client";
import { isReplyRequest, type ReplyResponse } from "../dialogs/delivery";
import { DELAYS, pause } from "../core/delays";
import { ChatSource, pageFetch, type JsonFetch } from "../dialogs/chats";
import { ChatCollector, withPageFallback, type ChatFetchRequest } from "./chat-collector";
import { REPLY_ALARM, ReplyCourier } from "./replies";

// Значок расширения открывает боковую панель (#123)
void chrome.sidePanel?.setPanelBehavior({ openPanelOnActionClick: true }).catch(() => undefined);

const storage = new ChromeStorage();
const hasAccess = (pattern: string) => chrome.permissions.contains({ origins: [pattern] });

const backend = new BackendClient(async (request) => executeApiRequest(request, (await loadConfig(storage)).server, fetch, hasAccess));

// Подтверждённые ответы работодателям (#48): раз в минуту, пока открыт Chrome
const courier = new ReplyCourier(
  storage,
  () => loadConfig(storage),
  backend,
  {
    // Нет открытых окон — Chrome вкладку не создаст: попробуем со следующим опросом
    open: (url) => chrome.tabs.create({ url, active: false }).then((tab) => tab.id ?? null, () => null),
    isOpen: (id) => chrome.tabs.get(id).then(() => true, () => false),
    close: async (id) => {
      const tab = await chrome.tabs.get(id).catch(() => null);
      if (tab && !tab.active) await chrome.tabs.remove(id).catch(() => undefined);
    },
  },
);

const viaPage: JsonFetch = async (url) => {
  for (const tab of await chrome.tabs.query({ url: "https://*.hh.ru/*", status: "complete" })) {
    const res = await chrome.tabs.sendMessage<ChatFetchRequest, { json?: unknown } | undefined>(tab.id!, { type: "hh-chat-fetch", url }).catch(() => undefined);
    if (res?.json) return res.json;
  }
  throw new Error("нет открытой вкладки hh.ru");
};
const collector = new ChatCollector(storage, () => loadConfig(storage), backend,
  () => new ChatSource(withPageFallback(pageFetch, viaPage), () => pause(DELAYS.click)));

void chrome.alarms.get(REPLY_ALARM).then((alarm) => alarm ?? chrome.alarms.create(REPLY_ALARM, { periodInMinutes: 1 }));
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name !== REPLY_ALARM) return;
  void (async () => {
    await courier.poll();
    if (!(await courier.busy())) await collector.tick();
  })();
});

// Просроченные снимки сбоев (#206) удаляются и тогда, когда новых нет
chrome.runtime.onStartup.addListener(() => void new FailureStore(storage).list());

// Фоновый service worker: единственное место, откуда расширение ходит в backend.
// Сообщения принимаются только от своего расширения (onMessage, не onMessageExternal)
chrome.runtime.onMessage.addListener((message: unknown, sender, sendResponse: (response: ApiResponse | TabResponse | ReplyResponse | { ok: boolean; error?: string }) => void) => {
  if (sender.id !== chrome.runtime.id) return false;

  // id вкладки и проверка вкладки-владельца очереди (#51); chrome.tabs.get без разрешения tabs — только id и статус.
  // Ответ асинхронный (return true), как у запросов к backend
  if (isTabRequest(message)) {
    const self = sender.tab?.id ?? null;
    const check = message.check;
    void (async () => {
      if (check === undefined) return sendResponse({ self });
      const open = await chrome.tabs.get(check).then(() => true, () => false);
      sendResponse({ self, open });
    })();
    return true;
  }

  // Панель на странице (#123): открыть настройки или боковую панель — content script этих API не имеет.
  // sidePanel.open Chrome разрешает только в ответ на действие пользователя: если жест не дошёл — подсказка в ответе
  if (isPanelBackgroundRequest(message)) {
    void (async () => {
      try {
        if (message.action === "open-options") await chrome.runtime.openOptionsPage();
        else if (sender.tab?.id !== undefined) await chrome.sidePanel.open({ tabId: sender.tab.id });
        sendResponse({ ok: true });
      } catch (e) {
        sendResponse({ ok: false, error: (e as Error).message });
      }
    })();
    return true;
  }

  if (isReplyRequest(message)) {
    void courier.handle(message, sender.tab?.id).then(sendResponse, (e: unknown) => sendResponse({ error: (e as Error).message }));
    return true;
  }

  if (!isApiRequest(message)) return false;
  void (async () => {
    const config = await loadConfig(storage);
    const fromExtensionPage = sender.url?.startsWith(chrome.runtime.getURL("")) ?? false;
    const response = await executeApiRequest(message, serverFor(message, config.server, fromExtensionPage), fetch, hasAccess);
    // Разрешение на адрес в сети даёт только страница настроек: запросить его из content script на hh.ru нельзя (#101).
    // Уже открытую страницу Chrome не дублирует, а выводит вперёд
    if (response.noAccess && !message.quiet) void chrome.runtime.openOptionsPage();
    sendResponse(response);
  })();
  return true; // ответ асинхронный
});
