import { Button, Callout, el, Segmented, Stat, type Child } from "@hh-autoapplier/ui";
import { mountKit } from "../kit";
import { PANEL_MODES, sectionsFor, SUBMIT_MODES, type PanelCommand, type PanelMode, type PanelSection, type PanelState, type SubmitMode } from "./model";
import PANEL_CSS from "./panel.css";

// Вид панели (#123): один для боковой панели браузера и для панели на странице. Рисует PanelState,
// действия отдаёт командами — что за ними стоит, решает владелец состояния (content script страницы).
// Узлы, стили и иконки — из UI kit (#129): Button, Segmented, Stat, Callout, Icon; своё — только раскладка (panel.css)

export interface ViewOptions {
  // Знак в шапке: «hh» + акцентная часть
  brand: [string, string];
  // Название сайта для подсказок: «hh.ru»
  site: string;
  // Журнал раскрыт сразу (в боковой панели места хватает)
  logOpen?: boolean;
  // Кнопка «свернуть» в шапке — только у панели на странице
  onCollapse?: () => void;
}

type Root = HTMLElement | ShadowRoot;

const fmtTime = (at: number) => new Date(at).toLocaleTimeString("ru-RU", { hour: "2-digit", minute: "2-digit" });

export class PanelView {
  readonly el = el("div", { className: "ap-root" });

  private state: PanelState | null = null;

  constructor(
    private send: (command: PanelCommand) => void,
    private options: ViewOptions,
  ) {}

  // Стили kit и панели — в тот же root: в shadow root страницы сайта стили документа не действуют
  mount(root: Root): void {
    const target = root instanceof ShadowRoot ? root : root.getRootNode();
    if (target instanceof ShadowRoot || target instanceof Document) mountKit(target, PANEL_CSS);
    this.el.replaceChildren(...this.build());
    root.append(this.el);
    this.bind();
  }

  // Элементы вида: data-ap="…"
  $<T extends HTMLElement = HTMLElement>(name: string): T {
    return this.el.querySelector<T>(`[data-ap="${name}"]`)!;
  }

  private build(): Node[] {
    const [mark, accent] = this.options.brand;
    const site = this.options.site;
    const ap = (name: string) => ({ "data-ap": name });
    const tag = <T extends HTMLElement>(node: T, name: string): T => {
      node.dataset.ap = name;
      return node;
    };
    const button = (name: string, text: string, kind?: "primary") => tag(Button(text, { kind, className: "ap-wide" }), name);
    const section = (name: PanelSection, ...children: Child[]) => el("section", { className: "ap-sec", "data-ap-section": name }, children);
    const hint = (text: string, name?: string) => el("div", { className: "ap-hint", textContent: text, ...(name ? ap(name) : {}) });
    const stat = (name: string, label: string) => {
      const tile = Stat({ value: "—", label });
      tag(tile.querySelector("b")!, name);
      return tile;
    };

    const modes = Segmented(PANEL_MODES.map((m) => ({ value: m.mode, label: m.label })), "side" as PanelMode,
      (mode) => this.send({ kind: "mode", mode }), { label: "Вид панели" });
    Array.from(modes.querySelectorAll("button")).forEach((b, i) => {
      b.dataset.apMode = PANEL_MODES[i].mode;
      b.title = PANEL_MODES[i].title;
    });

    const submitModes = tag(Segmented(SUBMIT_MODES.map((m) => ({ value: m.mode, label: m.label })), "dry" as SubmitMode, () => {}, { label: "Кто нажимает «Отправить»" }), "submit-modes");
    submitModes.classList.add("ap-submit");
    Array.from(submitModes.querySelectorAll("button")).forEach((b, i) => {
      b.dataset.apSubmit = SUBMIT_MODES[i].mode;
      b.title = SUBMIT_MODES[i].title;
    });

    const server = tag(Button("", { kind: "ghost", title: "Проверить связь с сервером", className: "ap-server" }), "server");
    server.append(el("span", { className: "ap-dot", ...ap("server-dot") }), el("span", ap("server-label")));
    const collapse = tag(Button("Свернуть в плашку", { kind: "ghost", icon: "chevron", iconOnly: true }), "collapse");
    collapse.hidden = true;

    const captcha = tag(Callout("Капча: работа на паузе — введите текст с картинки на странице"), "captcha");
    captcha.classList.add("ap-banner");
    captcha.hidden = true;

    const outdated = tag(el("div", { className: "card tight ap-confirm", hidden: true },
      el("div", ap("outdated-text")),
      el("div", { className: "actions" }, tag(Button("Перезапустить расширение", { kind: "primary" }), "reload"))), "outdated");

    return [
      el("div", { className: "ap-hd" },
        el("span", { className: "ap-mark" }, mark, el("b", { textContent: accent })),
        el("span", { className: "ap-title", ...ap("title") }),
        el("span", { className: "ap-ver", title: "Версия расширения", ...ap("version") }),
        el("span", { className: "ap-spacer" }),
        server,
        tag(Button("Настройки расширения", { kind: "ghost", icon: "admin", iconOnly: true }), "options"),
        collapse),
      el("div", { className: "ap-modes", ...ap("modes") }, modes),
      outdated,
      captcha,
      el("div", { className: "card tight ap-confirm", hidden: true, ...ap("confirm") },
        el("div", ap("confirm-text")),
        el("div", { className: "actions" }, tag(Button("", { kind: "danger" }), "confirm-yes"), tag(Button("Отмена"), "confirm-no"))),
      el("div", { className: "ap-body" },
        el("div", { className: "ap-step", ...ap("step") }),
        section("openSite", el("h3", { textContent: "Эта вкладка" }),
          el("div", { className: "ap-hint ap-lead", textContent: `Откройте ${site} — здесь появятся действия для открытой страницы.` }),
          button("site-open", `Открыть ${site}`)),
        section("sendSearch", el("h3", { textContent: "Эта страница" }),
          button("search-send", "", "primary"), hint("", "search-hint")),
        section("queue", el("h3", { textContent: "Очередь" }),
          el("div", { className: "kpis" }, stat("q-queued", "очередь"), stat("q-review", "проверка"), stat("q-run", "за запуск"), stat("q-daily", "за день")),
          el("div", { className: "ap-waiting", hidden: true, ...ap("waiting") },
            tag(Callout(""), "waiting-text"),
            el("div", { className: "ap-row" }, button("waiting-open", "Открыть форму", "primary"), button("waiting-skip", "Пропустить вакансию"))),
          button("queue-btn", ""),
          submitModes,
          hint("", "submit-hint")),
        section("syncChats", el("h3", { textContent: "Чаты" }),
          button("chats-sync", "Синхронизировать чаты с сервером", "primary"),
          hint("Статусы, приглашения и отказы — на сервер; разбор ответов — в Telegram и веб-интерфейсе."),
          hint("", "thanks")),
        section("syncChatsLink",
          button("chats-sync-link", "Синхронизировать чаты"),
          hint("Откроет страницу откликов и чатов и передаст их на сервер.")),
        section("oldTools",
          el("details", { className: "ap-old" }, el("summary", { textContent: "Старые инструменты" }),
            el("div", { className: "ap-hint ap-lead", textContent: "Открывают чаты с отказами по одному; отказы теперь разбирает сервер." }),
            el("div", { className: "ap-row" }, button("rej-next", "Next Отказ"), button("rej-auto", "Авто-отказ"))))),
      el("section", { className: "ap-sec", hidden: true, ...ap("failures") },
        button("failures-open", ""),
        hint(`Страница ${site} после сбоя, без личных данных. Скачать — в настройках расширения.`)),
      el("details", { className: "ap-log", open: !!this.options.logOpen, ...ap("log") },
        el("summary", {}, "Журнал", el("span", { className: "ap-log-last", ...ap("log-last") })),
        el("div", { className: "ap-log-lines", ...ap("log-lines") })),
    ];
  }

  private bind(): void {
    const click = (name: string, command: () => PanelCommand) => (this.$(name).onclick = () => this.send(command()));
    click("server", () => ({ kind: "server.check" }));
    click("options", () => ({ kind: "options.open" }));
    click("failures-open", () => ({ kind: "options.open" }));
    click("site-open", () => ({ kind: "site.open" }));
    click("search-send", () => ({ kind: "search.send" }));
    click("queue-btn", () => ({ kind: "queue.toggle" }));
    click("chats-sync", () => ({ kind: "chats.sync" }));
    click("chats-sync-link", () => ({ kind: "chats.sync" }));
    click("rej-next", () => ({ kind: "rejects.next" }));
    click("rej-auto", () => ({ kind: "rejects.auto" }));

    const collapse = this.$("collapse");
    collapse.hidden = !this.options.onCollapse;
    collapse.onclick = () => this.options.onCollapse?.();

    click("reload", () => ({ kind: "extension.reload" }));
    click("waiting-skip", () => ({ kind: "queue.skip" }));
    click("waiting-open", () => ({ kind: "queue.reopen" }));

    // Отправлять отклики само расширение начинает только с подтверждением.
    // Панель может жить в DOM страницы сайта: включить это может только действие человека (event.isTrusted), не скрипт страницы.
    // Выделение меняет update(): режим сменился, когда это подтвердил владелец состояния
    for (const button of this.submitButtons())
      button.onclick = async (event) => {
        const mode = button.dataset.apSubmit as SubmitMode;
        if (mode === this.state?.queue.submitMode) return;
        if (mode === "auto") {
          if (!event.isTrusted) return;
          if (!(await this.ask("Очередь начнёт сама отправлять отклики по-настоящему. Включить?", "Да, отправлять"))) return;
        }
        this.send({ kind: "queue.submitMode", mode });
      };
  }

  private submitButtons = () => Array.from(this.el.querySelectorAll<HTMLButtonElement>("[data-ap-submit]"));

  // Подтверждение в панели вместо confirm(). Новый вопрос отменяет предыдущий неотвеченный
  private pendingAnswer: ((yes: boolean) => void) | null = null;

  ask(message: string, yesLabel = "Да"): Promise<boolean> {
    this.pendingAnswer?.(false);
    const box = this.$("confirm");
    this.$("confirm-text").textContent = message;
    this.$("confirm-yes").textContent = yesLabel;
    box.hidden = false;
    return new Promise((resolve) => {
      const answer = (yes: boolean) => {
        this.pendingAnswer = null;
        box.hidden = true;
        resolve(yes);
      };
      this.pendingAnswer = answer;
      // Отвечает только человек: программный click() скрипта страницы игнорируется
      const onlyTrusted = (yes: boolean) => (event: Event) => {
        if (event.isTrusted) answer(yes);
      };
      this.$("confirm-yes").onclick = onlyTrusted(true);
      this.$("confirm-no").onclick = onlyTrusted(false);
    });
  }

  update(state: PanelState): void {
    this.state = state;
    const text = (name: string, value: string) => (this.$(name).textContent = value);

    text("title", state.pageTitle || this.options.site);
    text("version", `v${state.version}`);
    const dot = this.$("server-dot");
    dot.className = `ap-dot ${state.server.state}`;
    text("server-label", state.server.label);
    this.$("server").title = `${state.server.detail}\nНажмите, чтобы проверить связь`;
    for (const button of Array.from(this.el.querySelectorAll<HTMLButtonElement>("[data-ap-mode]"))) {
      const on = button.dataset.apMode === state.mode;
      button.classList.toggle("on", on);
      button.setAttribute("aria-pressed", String(on));
    }

    this.$("outdated").hidden = !state.outdated;
    text("outdated-text", state.outdated ? `Файлы расширения обновлены до ${state.version}, но Chrome ещё выполняет ${state.outdated}. Перезапустите расширение, затем обновите вкладки ${this.options.site}.` : "");

    this.$("captcha").hidden = !state.captcha;
    text("step", state.step);

    const shown = new Set<PanelSection>(sectionsFor(state.page, state.queue.running));
    for (const section of Array.from(this.el.querySelectorAll<HTMLElement>("[data-ap-section]")))
      section.hidden = !shown.has(section.dataset.apSection as PanelSection);

    // Выдача → поиск на сервере: без имени поиска отправлять некуда
    const search = state.importSearch.trim();
    const send = this.$<HTMLButtonElement>("search-send");
    send.textContent = search ? `Отправить страницу в поиск «${search}»` : "Отправить страницу в поиск";
    send.disabled = !search;
    text("search-hint", search ? "Сервер отберёт и оценит вакансии, отклик — из очереди" : "Задайте поиск для выдачи в настройках расширения");

    const q = state.queue;
    const sq = state.serverQueue;
    text("q-queued", sq ? String(sq.queued) : "—");
    text("q-review", sq ? String(sq.review) : "—");
    text("q-run", q.runLimit > 0 ? `${q.runApplied}/${q.runLimit}` : String(q.runApplied));
    text("q-daily", `${q.daily}/${q.dailyLimit}`);
    const queueBtn = this.$<HTMLButtonElement>("queue-btn");
    queueBtn.textContent = !q.running ? "Запустить очередь" : q.elsewhere ? "Остановить очередь (идёт в другой вкладке)" : "Остановить очередь";
    // Ждём человека с закрытой формой: главная кнопка — «Открыть форму», вторая красная рядом сбивает
    queueBtn.classList.toggle("primary", q.running && q.waiting !== "away");
    for (const button of this.submitButtons()) {
      const on = button.dataset.apSubmit === q.submitMode;
      button.classList.toggle("on", on);
      button.setAttribute("aria-pressed", String(on));
      // Прежняя версия команду смены режима может не знать
      button.disabled = !!state.outdated;
    }
    text("submit-hint", SUBMIT_MODES.find((m) => m.mode === q.submitMode)?.title ?? "");
    this.$("waiting").hidden = !q.waiting;
    text("waiting-text", q.waiting === "away"
      ? "Отклик не отправлен. Откройте форму снова или пропустите вакансию"
      : "Форма заполнена. Проверьте её и отправьте отклик кнопкой на странице");
    this.$("waiting-open").hidden = q.waiting !== "away";

    text("thanks", `«Спасибо» на новые отказы: ${state.thanksOnReject ? "включено" : "выключено"} (в настройках)`);
    this.$("rej-auto").textContent = state.rejectsActive ? "Стоп отказ" : "Авто-отказ";

    this.$("failures").hidden = !state.failures;
    text("failures-open", `Снимки сбоев: ${state.failures}`);

    this.renderLog(state);
  }

  private renderLog(state: PanelState): void {
    const box = this.$("log-lines");
    const atBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 8;
    box.replaceChildren(...state.log.map((line) => el("div", { className: line.level }, el("time", { textContent: fmtTime(line.at) }), line.text)));
    if (!state.log.length) box.append(el("div", { textContent: "Пока пусто" }));
    const last = state.log.at(-1);
    this.$("log-last").textContent = last ? `· ${last.text}` : "";
    if (atBottom) box.scrollTop = box.scrollHeight;
  }
}
