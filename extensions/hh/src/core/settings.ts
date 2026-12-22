import type { BackendClient } from "../api/client";
import { fetchLink } from "../api/server-link";
import type { Logger } from "../infra/logger";
import type { KeyValueStorage } from "../infra/storage";
import type { PanelMode, SubmitMode } from "../shared/panel/model";
import type { PanelStore } from "../shared/panel/store";
import { saveConfig, type AppConfig } from "./config";

// Настройки, которые меняются из панели: кто нажимает «Отправить» в очереди и вид панели. Остальное (сервер, лимиты, тексты) —
// на странице настроек расширения (#123); их изменения приходят через watchConfig
export class Settings {
  constructor(
    private config: AppConfig,
    private storage: KeyValueStorage,
    private panel: PanelStore,
    private logger: Logger,
    private backend: Pick<BackendClient, "getServerVersion" | "getStats">,
  ) {}

  private save = () => saveConfig(this.storage, this.config);

  // Индикатор связи и сводка очереди. quiet — фоновая проверка: без лишнего в журнале и без открытия настроек
  async refreshServer(quiet: boolean) {
    if (!quiet) this.panel.setServer({ state: "checking", label: "проверяю", detail: "Проверяю связь с сервером…" });
    const { link, queue } = await fetchLink(this.backend, quiet);
    this.panel.setServer(link, queue);
    if (!quiet) this.logger.log(link.detail, link.state === "ok" ? "success" : "warn");
  }

  checkServer() {
    return this.refreshServer(false);
  }

  async setSubmitMode(mode: SubmitMode) {
    this.config.submitMode = mode;
    await this.save();
    this.panel.setSettings(panelSettings(this.config));
    this.logger.log(SUBMIT_MODE_LOG[mode], mode === "auto" ? "warn" : "info");
  }

  async setPanelMode(mode: PanelMode) {
    if (this.config.panelMode === mode) return;
    this.config.panelMode = mode;
    await this.save();
    this.panel.setSettings(panelSettings(this.config));
  }
}

export const SUBMIT_MODE_LOG: Record<SubmitMode, string> = {
  dry: "Пробный режим включён: отклики не отправляются",
  manual: "Режим «нажимаю сам» включён: форма заполняется, «Отправить» нажимаете вы",
  auto: "Режим «авто» включён: отклики отправляет расширение",
};

export const panelSettings = (c: AppConfig) => ({
  submitMode: c.submitMode,
  dailyLimit: c.dailyLimit,
  runLimit: c.queueRunLimit,
  importSearch: c.importSearch,
  thanksOnReject: c.thanksOnReject,
  mode: c.panelMode,
});
