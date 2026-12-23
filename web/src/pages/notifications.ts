// Аккаунт → Уведомления (#240): по каждому событию — Telegram и пуш браузера, со звуком или без; тихие часы по Москве
import { api, put } from "../api/http";
import type { NotificationMode, NotificationSettings } from "../api/types";
import { act } from "../state";
import { Button, Checks, el, Form, FormGrid, Field, StackTable, Toolbar } from "@hh-autoapplier/ui";

const EVENTS: Record<string, string> = {
  EmployerReply: "Приглашение или вопрос работодателя",
  ExternalLink: "Анкета или тест вне hh.ru",
  Review: "Отклик ждёт проверки",
  Questionnaire: "Анкета без ответа, отклик пропущен",
  Captcha: "Капча на hh.ru",
  SignedOut: "Нет входа в hh.ru",
  DailyLimit: "Дневной лимит откликов",
  LlmUnavailable: "Сбой или лимит LLM",
  LlmQuality: "LLM часто ошибается",
  SourceBlocked: "Сбор вакансий заблокирован",
};

const MODES: [NotificationMode, string][] = [["Sound", "Со звуком"], ["Silent", "Без звука"], ["Off", "Не присылать"]];
const url = "/api/notifications/settings";

export async function notificationSettings(): Promise<HTMLElement> {
  const settings = await api<NotificationSettings>(url);
  const title = el("h2", { textContent: "Уведомления" });
  if (!settings.telegram && !settings.push)
    return el("div", { className: "card", id: "notifications" }, title,
      el("p", { className: "muted", textContent: "На сервере не настроены ни бот Telegram, ни уведомления браузера." }));

  const mode = (event: string, channel: string, value: NotificationMode) => {
    const select = el("select", { "aria-label": `${event}: ${channel}` }, MODES.map(([id, text]) => el("option", { value: id, textContent: text })));
    select.value = value;
    return select;
  };
  const rows = settings.events.map((e) => {
    const name = EVENTS[e.kind] ?? e.kind;
    return { kind: e.kind, name, telegram: mode(name, "Telegram", e.telegram), push: mode(name, "браузер", e.push) };
  });

  // Канала нет на сервере — нет и столбца; его значения уходят обратно как были
  const channels = [
    ...(settings.telegram ? [{ title: "Telegram", of: (r: typeof rows[number]) => r.telegram }] : []),
    ...(settings.push ? [{ title: "Браузер", of: (r: typeof rows[number]) => r.push }] : []),
  ];

  const quiet = el("input", { type: "checkbox", checked: settings.quietFrom != null });
  const from = el("input", { type: "time", required: true, value: settings.quietFrom ?? "23:00" });
  const to = el("input", { type: "time", required: true, value: settings.quietTo ?? "08:00" });
  const sync = () => { from.disabled = to.disabled = !quiet.checked; };
  quiet.addEventListener("change", sync);
  sync();

  const save = Button("Сохранить", { kind: "primary", type: "submit" });
  const form = Form({ submit: save, onSubmit: () => act(() => put(url, {
    events: rows.map((r) => ({ kind: r.kind, telegram: r.telegram.value, push: r.push.value })),
    quietFrom: quiet.checked ? from.value : null,
    quietTo: quiet.checked ? to.value : null,
  }), "Уведомления сохранены") },
  title,
  StackTable([{ title: "Событие" }, ...channels.map((c) => ({ title: c.title }))], rows.map((r) => [r.name, ...channels.map((c) => c.of(r))])),
  FormGrid(Checks("Тихие часы", [["Присылать всё без звука", quiet]]), Field("С", from), Field("До", to)),
  Toolbar([save], { after: true }),
  el("p", { className: "muted small", textContent: "Время московское. Настройки браузера общие для всех устройств, а включаются уведомления на каждом отдельно." }));
  form.id = "notifications";
  return form;
}
