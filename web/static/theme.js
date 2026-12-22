// Тема (#120): system | dark | light и главный цвет (#222, ACCENTS в UI kit), выбор в localStorage. Подключён в <head> до стилей и отрисовки, чтобы страница не мигала;
// отдельным файлом — встроенные скрипты запрещает CSP (#172)
try { const t = localStorage.getItem("theme"); if (t === "dark" || t === "light") document.documentElement.dataset.theme = t; } catch {}
try { const a = localStorage.getItem("accent"); if (a) document.documentElement.dataset.accent = a; } catch {}
