import { serverOriginPattern } from "../api/transport";
import type { AppConfig, ServerSettings } from "../core/config";
import { isAccent } from "@hh-autoapplier/ui";
import { isPanelMode } from "../shared/panel/model";

// Форма страницы настроек (#123): значения полей как строки, проверка и перенос в конфиг — без DOM, чтобы тестировать
export interface SettingsForm {
  url: string;
  // Пусто — оставить сохранённый токен
  apiKey: string;
  importSearch: string;
  dailyLimit: string;
  queueRunLimit: string;
  rejectionReply: string;
  thanksOnReject: boolean;
  sendApprovedReplies: boolean;
  autoChatSync: boolean;
  letter: string;
  panelMode: string;
  accent: string;
}

export type FormField = keyof SettingsForm;

export type FormResult = { ok: true; config: AppConfig } | { ok: false; errors: Partial<Record<FormField, string>> };

export const toForm = (c: AppConfig): SettingsForm => ({
  url: c.server.url,
  apiKey: "",
  importSearch: c.importSearch,
  dailyLimit: String(c.dailyLimit),
  queueRunLimit: String(c.queueRunLimit),
  rejectionReply: c.rejectionReply,
  thanksOnReject: c.thanksOnReject,
  sendApprovedReplies: c.sendApprovedReplies,
  autoChatSync: c.autoChatSync,
  letter: c.coverLetterTemplate,
  panelMode: c.panelMode,
  accent: c.accent,
});

const int = (s: string) => (/^\s*\d+\s*$/.test(s) ? parseInt(s, 10) : NaN);

const cleanUrl = (url: string) => url.trim().replace(/\/+$/, "");

// Сервер, как он введён в форме (#193): пустой токен — сохранённый
export const draftServer = (config: AppConfig, form: Pick<SettingsForm, "url" | "apiKey">): ServerSettings => ({
  url: cleanUrl(form.url),
  apiKey: form.apiKey.trim() || config.server.apiKey,
});

// Есть ли в форме то, чего нет в сохранённых настройках
export function hasChanges(config: AppConfig, form: SettingsForm): boolean {
  const saved = toForm(config);
  return (Object.keys(saved) as FormField[]).some((key) => saved[key] !== form[key]);
}

// Форма поверх свежего конфига: поля, которых на странице нет (пробный режим очереди), не трогаются
export function applyForm(config: AppConfig, form: SettingsForm): FormResult {
  const errors: Partial<Record<FormField, string>> = {};
  const url = cleanUrl(form.url);
  if (!serverOriginPattern(url)) errors.url = "Адрес должен начинаться с http:// или https://";
  const dailyLimit = int(form.dailyLimit);
  if (!(dailyLimit >= 1)) errors.dailyLimit = "Целое число от 1";
  const queueRunLimit = int(form.queueRunLimit);
  if (!(queueRunLimit >= 0)) errors.queueRunLimit = "Целое число от 0 (0 — без ограничения)";
  const rejectionReply = form.rejectionReply.trim();
  if (!rejectionReply) errors.rejectionReply = "Текст ответа не может быть пустым";
  const letter = form.letter.trim();
  if (!letter) errors.letter = "Письмо не может быть пустым";
  if (!isPanelMode(form.panelMode)) errors.panelMode = "Неизвестный вид панели";
  if (!isAccent(form.accent)) errors.accent = "Неизвестный цвет";
  if (Object.keys(errors).length) return { ok: false, errors };

  return {
    ok: true,
    config: {
      ...config,
      server: draftServer(config, form),
      importSearch: form.importSearch.trim(),
      dailyLimit,
      queueRunLimit,
      rejectionReply,
      thanksOnReject: form.thanksOnReject,
      sendApprovedReplies: form.sendApprovedReplies,
      autoChatSync: form.autoChatSync,
      coverLetterTemplate: letter,
      panelMode: isPanelMode(form.panelMode) ? form.panelMode : config.panelMode,
      accent: isAccent(form.accent) ? form.accent : config.accent,
    },
  };
}

// Токен не показываем целиком: только начало и последние символы
export const maskToken = (token: string) => (!token ? "" : token.length <= 8 ? "••••" : `${token.slice(0, 3)}••••${token.slice(-4)}`);
