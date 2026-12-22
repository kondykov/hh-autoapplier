import { DEFAULT_ACCENT, isAccent, type Accent } from "@hh-autoapplier/ui";
import type { KeyValueStorage } from "../infra/storage";
import { isPanelMode, isSubmitMode, type PanelMode, type SubmitMode } from "../shared/panel/model";

// Backend: адрес и ключ X-Api-Key. Запросы к нему делает фоновый service worker расширения
export interface ServerSettings {
  url: string;
  apiKey: string;
}

export const DEFAULT_SERVER: ServerSettings = { url: "http://127.0.0.1:8080", apiKey: "" };

// Отбор вакансий, резюме и письма под вакансию — на backend (#27); здесь только исполнение и запасные значения
export interface AppConfig {
  // Письмо, если backend не прислал своего (LLM выключена или не успела)
  coverLetterTemplate: string;
  dailyLimit: number;
  // Откликов за один запуск очереди: после стольких отправленных очередь останавливается сама; 0 — без ограничения
  queueRunLimit: number;
  server: ServerSettings;
  // Поиск на сервере, в который уходит выдача со страницы (POST /api/import)
  importSearch: string;
  // Кто нажимает «Отправить» в очереди (#207): по умолчанию никто (пробный режим), меняется только явно в панели
  submitMode: SubmitMode;
  // Автоответ на новый отказ работодателя (решение владельца 2026-10-26); отправляется, только где hh.ru разрешает писать
  rejectionReply: string;
  // «Спасибо» на новые отказы при синхронизации чатов (#123): галочка на странице настроек
  thanksOnReject: boolean;
  // Вводить и отправлять в чаты hh.ru ответы, подтверждённые в веб-интерфейсе или Telegram (#48, решение владельца 2026-12-22)
  sendApprovedReplies: boolean;
  // Забирать новые сообщения из чатов hh.ru без кнопки, примерно раз в полчаса (решение владельца 2026-12-22)
  autoChatSync: boolean;
  // Вид панели (#123): боковая панель браузера, плавающая на странице или плашка; связь со страницей у всех одна
  panelMode: PanelMode;
  // Главный цвет панели и настроек (#222); веб хранит свой выбор отдельно
  accent: Accent;
}

declare const __DEFAULT_LETTER__: string | undefined;
const LOCAL_LETTER = typeof __DEFAULT_LETTER__ === "string" ? __DEFAULT_LETTER__ : "";

// Личные данные (имя, контакты) задаются пользователем в настройках, а не хранятся в коде
export const DEFAULT_CONFIG: AppConfig = {
  coverLetterTemplate: LOCAL_LETTER || "Здравствуйте.\nМеня заинтересовала ваша вакансия.\n\nС уважением,",
  dailyLimit: 150,
  queueRunLimit: 0,
  server: DEFAULT_SERVER,
  importSearch: "",
  submitMode: "dry",
  rejectionReply: "Спасибо за ответ и удачи в поиске!",
  thanksOnReject: true,
  sendApprovedReplies: true,
  autoChatSync: true,
  panelMode: "side",
  accent: DEFAULT_ACCENT,
};

const KEY = "hh_autoapply_config";

// Только известные поля: настройки прежнего локального отбора (presets, rules, resumes, searchRedirectUrl) отбрасываются
export async function loadConfig(storage: KeyValueStorage): Promise<AppConfig> {
  return fromSaved(await storage.get<SavedConfig>(KEY, {}));
}

// Настройки, сохранённые другой вкладкой (#51): пробный режим и лимиты действуют сразу, а не со следующей страницы
export function watchConfig(storage: KeyValueStorage, onChange: (config: AppConfig) => void): void {
  storage.watch(KEY, (value) => onChange(fromSaved((value ?? {}) as SavedConfig)));
}

// До #207 режимов было два и хранилась галочка пробного режима. Версия без submitMode его не увидит и включит пробный режим
type SavedConfig = Partial<AppConfig> & { queueDryRun?: boolean };

function savedSubmitMode(saved: SavedConfig): SubmitMode {
  if (isSubmitMode(saved.submitMode)) return saved.submitMode;
  return saved.submitMode === undefined && saved.queueDryRun === false ? "auto" : DEFAULT_CONFIG.submitMode;
}

function fromSaved(saved: SavedConfig): AppConfig {
  return {
    coverLetterTemplate: saved.coverLetterTemplate ?? DEFAULT_CONFIG.coverLetterTemplate,
    dailyLimit: saved.dailyLimit ?? DEFAULT_CONFIG.dailyLimit,
    queueRunLimit: saved.queueRunLimit ?? DEFAULT_CONFIG.queueRunLimit,
    server: { ...DEFAULT_SERVER, ...saved.server },
    importSearch: saved.importSearch ?? DEFAULT_CONFIG.importSearch,
    submitMode: savedSubmitMode(saved),
    rejectionReply: saved.rejectionReply ?? DEFAULT_CONFIG.rejectionReply,
    thanksOnReject: saved.thanksOnReject ?? DEFAULT_CONFIG.thanksOnReject,
    sendApprovedReplies: saved.sendApprovedReplies ?? DEFAULT_CONFIG.sendApprovedReplies,
    autoChatSync: saved.autoChatSync ?? DEFAULT_CONFIG.autoChatSync,
    panelMode: isPanelMode(saved.panelMode) ? saved.panelMode : DEFAULT_CONFIG.panelMode,
    accent: isAccent(saved.accent) ? saved.accent : DEFAULT_CONFIG.accent,
  };
}

export function saveConfig(storage: KeyValueStorage, config: AppConfig): Promise<void> {
  return storage.set(KEY, config);
}
