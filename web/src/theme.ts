// Тема: системная → тёмная → светлая; выбор — в localStorage (может быть недоступен — тогда только на эту вкладку).
// До отрисовки тему ставит встроенный скрипт index.html, чтобы страница не мигала
import { type Accent, ACCENTS, type ChoiceOption, Icon, type IconName, isAccent } from "@hh-autoapplier/ui";

export type Theme = "system" | "dark" | "light";
const THEMES: [Theme, IconName, string][] = [["system", "theme", "Тема: как в системе"], ["dark", "moon", "Тема: тёмная"], ["light", "sun", "Тема: светлая"]];
// Полоса окна приложения: --bg темы (tokens.css); те же значения — в meta theme-color index.html
const BAR_COLORS = { light: "#fafaf9", dark: "#0f1114" };
let button: HTMLButtonElement | null = null;

export const currentTheme = (): Theme => (document.documentElement.dataset.theme as Theme | undefined) ?? "system";

function applyTheme(name: Theme): void {
  if (name === "system") delete document.documentElement.dataset.theme;
  else document.documentElement.dataset.theme = name;
  for (const meta of document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]'))
    meta.content = BAR_COLORS[name === "system" ? (meta.getAttribute("media")?.includes("dark") ? "dark" : "light") : name];
  const [, icon, title] = THEMES.find(([n]) => n === name) ?? THEMES[0];
  if (!button) return;
  button.replaceChildren(Icon(icon));
  button.title = title;
  button.setAttribute("aria-label", title);
}

export function setTheme(name: Theme): void {
  try {
    if (name === "system") localStorage.removeItem("theme");
    else localStorage.setItem("theme", name);
  } catch { /* хранилище недоступно: тема только на эту вкладку */ }
  applyTheme(name);
}

// Следующая тема по кругу
export function cycleTheme(): void {
  const now = currentTheme();
  setTheme(THEMES[(THEMES.findIndex(([n]) => n === now) + 1) % THEMES.length][0]);
}

// Подпись и значок текущей темы — для пункта меню аккаунта (#128)
export function themeLabel(): { label: string; icon: IconName } {
  const [, icon, label] = THEMES.find(([n]) => n === currentTheme()) ?? THEMES[0];
  return { label, icon };
}

// Кнопка в шапке (на странице входа; после входа тема — в меню аккаунта) перебирает темы по кругу
export function initThemeButton(node: HTMLButtonElement): void {
  button = node;
  node.onclick = cycleTheme;
  applyTheme(currentTheme());
}

// Главный цвет (#222): в этом браузере, как и тема; до отрисовки его ставит static/theme.js.
// Без выбора — свой цвет темы оформления («Газета» — кобальт); бордовый прежнего интерфейса остаётся выбором
export type AccentChoice = Accent | "theme";
export const ACCENT_CHOICES: ChoiceOption<AccentChoice>[] = [
  { value: "theme", label: "Как в теме", color: "var(--own-accent)" },
  // Синий kit почти совпадает с кобальтом темы
  ...ACCENTS.filter((a) => a.value !== "blue"),
];

export function currentAccent(): AccentChoice {
  const value = document.documentElement.dataset.accent;
  return isAccent(value) && value !== "blue" ? value : "theme";
}

export function chooseAccent(value: AccentChoice): void {
  try {
    if (value === "theme") localStorage.removeItem("accent");
    else localStorage.setItem("accent", value);
  } catch { /* хранилище недоступно: цвет только на эту вкладку */ }
  if (value === "theme") delete document.documentElement.dataset.accent;
  else document.documentElement.dataset.accent = value;
}
