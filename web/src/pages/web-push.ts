import { api, del, put } from "../api/http";
import { act, app } from "../state";
import { Button, Card, Toolbar, el } from "@hh-autoapplier/ui";

interface Device {
  id: string;
  fingerprint: string;
}

interface Settings {
  publicKey: string | null;
  devices: Device[];
}

const endpoint = "/api/web-push";

function serverKey(value: string): Uint8Array<ArrayBuffer> {
  const base64 = value.replace(/-/g, "+").replace(/_/g, "/").padEnd(Math.ceil(value.length / 4) * 4, "=");
  return Uint8Array.from(atob(base64), char => char.charCodeAt(0));
}

// У браузера есть endpoint, а сервер возвращает только его отпечаток.
async function fingerprint(address: string): Promise<string> {
  const digest = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(new URL(address).href));
  return Array.from(new Uint8Array(digest), byte => byte.toString(16).padStart(2, "0")).join("");
}

// Сразу после первого открытия worker ещё регистрируется — ждём его, но недолго: при сбое регистрации ready не наступит
async function workerRegistration(): Promise<ServiceWorkerRegistration | undefined> {
  return await navigator.serviceWorker.getRegistration("/")
    ?? await Promise.race([navigator.serviceWorker.ready, new Promise<undefined>((resolve) => { setTimeout(resolve, 3000); })]);
}

export async function browserNotifications(): Promise<HTMLElement> {
  const title = "Уведомления браузера";
  const info = (textContent: string) => Card({ title }, el("p", { className: "muted", textContent }));
  if (!window.isSecureContext)
    return info("Уведомления работают только по HTTPS — откройте приложение по защищённому адресу.");
  if (!("serviceWorker" in navigator) || !("PushManager" in window) || !("Notification" in window))
    return info("Этот браузер не поддерживает уведомления приложения. Сейчас они работают в Chrome, Edge и других браузерах на Chromium.");

  try {
    const [settings, registration] = await Promise.all([
      api<Settings>(endpoint),
      workerRegistration(),
    ]);
    if (!registration)
      return info("Уведомления не запустились. Обновите страницу и попробуйте снова.");

    const subscription = await registration.pushManager.getSubscription();
    const currentFingerprint = subscription && await fingerprint(subscription.endpoint);
    const device = settings.devices.find(item => item.fingerprint === currentFingerprint);

    if (subscription && device) {
      const disable = Button("Отключить", { onClick: () => act(async () => {
        await del(`${endpoint}/devices/${device.id}`);
        await subscription.unsubscribe();
      }, () => { void app.render(); return "Уведомления на этом устройстве отключены"; }) });
      return Card({ title }, Toolbar(["Включены на этом устройстве", disable]));
    }
    const key = settings.publicKey;
    if (!key)
      return info("Уведомления браузера не настроены на сервере.");
    if (Notification.permission === "denied")
      return info("Уведомления заблокированы в настройках браузера.");

    const enable = Button("Включить", { kind: "primary", onClick: () => act(async () => {
      if (await Notification.requestPermission() !== "granted")
        throw new Error("Браузер не разрешил уведомления");

      // Если здесь раньше подписался другой аккаунт, создаём отдельную подписку.
      if (subscription)
        await subscription.unsubscribe();
      const active = await navigator.serviceWorker.ready;
      const created = await active.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: serverKey(key) });
      const keys = created.toJSON().keys;
      try {
        if (!keys?.p256dh || !keys.auth)
          throw new Error("Браузер не вернул ключи подписки");
        await put(`${endpoint}/devices`, { endpoint: created.endpoint, publicKey: keys.p256dh, authSecret: keys.auth });
      } catch (error) {
        await created.unsubscribe().catch(() => undefined);
        throw error;
      }
    }, () => { void app.render(); return "Уведомления на этом устройстве включены"; }) });
    return Card({ title }, Toolbar(["Выключены на этом устройстве", enable]));
  } catch {
    return info("Не удалось проверить состояние уведомлений браузера.");
  }
}
