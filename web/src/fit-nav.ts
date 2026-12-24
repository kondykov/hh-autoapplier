// Разделы в шапке (#222): если не помещаются — сначала меньше отступы, потом значки вместо подписей, на планшете — одни значки
const STEPS = ["tight", "icons", "mini"];

export function fitNav(top: HTMLElement, nav: HTMLElement): void {
  for (const step of ["", ...STEPS]) {
    top.classList.remove(...STEPS);
    // Меню столбцом («Конвейер»): по ширине подгонять нечего
    if (getComputedStyle(top).flexDirection === "column") return;
    if (step) top.classList.add(step);
    if (nav.scrollWidth <= nav.clientWidth) return;
  }
}

// Место меняют окно, счётчики разделов, имя в меню и выбор «Данные». Классы шапки наблюдатель не слушает: своя же правка его не будит
export function watchNav(top: HTMLElement, nav: HTMLElement): void {
  const fit = () => fitNav(top, nav);
  new ResizeObserver(fit).observe(top);
  new MutationObserver(fit).observe(top, { subtree: true, childList: true, characterData: true, attributes: true, attributeFilter: ["hidden"] });
  void document.fonts?.ready.then(fit);
}
