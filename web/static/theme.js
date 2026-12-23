// Вид (#120): system | dark | light, тема оформления (#248, LOOKS) и главный цвет (#222, ACCENTS в UI kit), выбор в localStorage. Подключён в <head> до стилей и отрисовки, чтобы страница не мигала;
// синий прежнего интерфейса — это теперь свой цвет темы; отдельным файлом — встроенные скрипты запрещает CSP (#172)
try { const t = localStorage.getItem("theme"); if (t === "dark" || t === "light") document.documentElement.dataset.theme = t; } catch {}
try { const l = localStorage.getItem("look"); if (l === "conveyor") document.documentElement.dataset.look = l; } catch {}
try { const a = localStorage.getItem("accent"); if (a && a !== "blue") document.documentElement.dataset.accent = a; } catch {}
