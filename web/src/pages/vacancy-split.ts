// Список вакансий и подробности рядом (#222): слева строки, справа карточка выбранной. Общее для «Вакансий» и «Писем».
// Карточки всех вакансий остаются в узле, поэтому живое обновление сохраняет черновики и итоги решений; видна одна
import { el, nodes, SplitHead, SplitRow, SplitView, type Child, type SplitRowOptions } from "@hh-autoapplier/ui";
import type { Vacancy } from "../api/types";
import { isManual, plural, salary, sourceName, statusPill, vacancyRegions } from "../format";
import { app } from "../state";
import { liveVacancyList } from "./live-vacancy-list";

interface VacancySplitOptions {
  // Вакансия из адреса; нет — открыта первая, на телефоне — сам список
  id?: string;
  // Адрес раздела с открытой вакансией и без неё
  link: (id?: string) => string;
  card: (v: Vacancy) => HTMLElement;
  score: (v: Vacancy) => number;
  // Первое в серой строке: чем эта вакансия отличается в списке
  lead?: (v: Vacancy) => string | false | null | undefined;
  // Под названием: почему вакансия здесь
  note?: (v: Vacancy) => SplitRowOptions["note"];
  // Над списком: сколько осталось; зовётся при каждом изменении карточек
  head?: (cards: HTMLElement[]) => Child;
  // Вид «таблица»: город, зарплата, сайт и состояние — столбцами
  table?: boolean;
  empty: string;
  keepDecided?: boolean;
}

export interface VacancySplit {
  node: HTMLElement;
  // Свежие данные с сервера; true — карточки изменились
  update: (items: Vacancy[]) => boolean;
  select: (id: string) => void;
  // Карточка, которую выбрал человек; null — открыта первая по умолчанию или, на телефоне, виден список
  current: () => HTMLElement | null;
  cards: () => HTMLElement[];
  // Нерешённая вакансия после этой, а если таких нет — первая нерешённая
  nextOpen: (id: string) => string | undefined;
}

const narrow = () => window.matchMedia?.("(max-width: 720px)").matches ?? false;
const savedTop = () => (history.state as { listTop?: number } | null)?.listTop ?? 0;
const idOf = (node: Element | undefined) => (node as HTMLElement | undefined)?.dataset.liveVacancy;

export const rejectionsText = (v: Vacancy) => v.employerRejections ? `отказывал ${plural(v.employerRejections.count, "раз", "раза", "раз")}` : null;

export function vacancySplit(options: VacancySplitOptions): VacancySplit {
  const list = el("div");
  const rows = el("div");
  const byId = new Map<string, Vacancy>();
  let selected = options.id;
  let shown: string | undefined;
  let listTop = savedTop();

  const cards = () => [...list.querySelectorAll<HTMLElement>("[data-live-vacancy]")];
  const isOpen = () => node.classList.contains("open");
  const rowOf = (id: string | undefined) => [...rows.children].find((row): row is HTMLElement => (row as HTMLElement).dataset.row === id);

  const show = () => {
    const all = cards();
    const found = selected !== undefined && all.some((card) => idOf(card) === selected);
    shown = found ? selected : idOf(all[0]);
    node.classList.toggle("open", found);
    for (const card of all) {
      const id = idOf(card);
      card.hidden = id !== shown;
      const row = rowOf(id);
      if (id === shown) row?.setAttribute("aria-current", "true");
      else row?.removeAttribute("aria-current");
      row?.classList.toggle("decided", card.classList.contains("decided"));
    }
  };

  const select = (id: string) => {
    const opening = !isOpen();
    // Место в списке — в записи истории: вернуться к нему можно и «← К списку», и «Назад» браузера
    if (opening) {
      listTop = window.scrollY;
      history.replaceState({ listTop }, "");
    }
    selected = id;
    // Первое открытие — новая запись, переход между вакансиями — на месте
    app.navigate(options.link(id), { replace: !opening, render: false });
    show();
    node.querySelector(".split-detail")?.scrollTo?.({ top: 0 });
    if (narrow()) node.scrollIntoView?.({ block: "start" });
    else rowOf(id)?.scrollIntoView?.({ block: "nearest" });
  };

  const back = () => {
    selected = undefined;
    app.navigate(options.link(), { replace: true, render: false });
    show();
    window.scrollTo(0, listTop);
  };

  const head = el("div");
  const node = SplitView(rows, list, { head: [head, options.table ? SplitHead(["Балл", "Вакансия", "Город", "Зарплата", "Сайт", "Состояние"]) : null], label: "Список вакансий", back: "← К списку", onBack: back });
  node.classList.toggle("table", !!options.table);

  // Строка — на каждую карточку: и на решённую, и на черновик вакансии, которая из списка уже вышла
  const renderRows = () => {
    const focused = (document.activeElement as HTMLElement | null)?.dataset.row;
    rows.replaceChildren(...cards().map((card) => byId.get(idOf(card)!)!).map((v) => {
      const row = SplitRow({ href: options.link(v.id), title: v.title, score: options.score(v), flag: options.note ? null : rejectionsText(v), note: options.note?.(v), short: v.company,
        cells: options.table ? [vacancyRegions(v) || "—", salary(v) ?? "не указана", sourceName(v), statusPill(v.status, isManual(v))] : undefined,
        meta: [options.lead?.(v), v.company, vacancyRegions(v), v.workFormat], aside: salary(v), onSelect: () => select(v.id) });
      row.dataset.row = v.id;
      return row;
    }));
    if (options.head) head.replaceChildren(...nodes(options.head(cards())));
    if (focused) rowOf(focused)?.focus({ preventScroll: true });
  };

  // Новая карточка невыбранной вакансии скрыта сразу: появись она на миг, сбились бы прокрутка и фокус
  const updateCards = liveVacancyList(list, (v) => {
    const card = options.card(v);
    card.hidden = shown !== undefined && v.id !== shown;
    return card;
  }, options);

  const update = (items: Vacancy[]) => {
    const at = cards().findIndex((card) => idOf(card) === shown);
    for (const v of items) byId.set(v.id, v);
    const changed = updateCards(items);
    const left = cards();
    // Открытая ушла из списка (отправлена, решена в другом месте) — на её месте следующая; на телефоне — снова список
    if (shown && !left.some((card) => idOf(card) === shown)) selected = isOpen() && !narrow() ? idOf(left[Math.min(at, left.length - 1)]) : undefined;
    renderRows();
    show();
    return changed;
  };

  // Решение и отмена меняют карточку — строка гаснет и возвращается вместе с ней
  new MutationObserver(() => { renderRows(); show(); }).observe(list, { subtree: true, childList: true, attributes: true, attributeFilter: ["class"] });
  // Узел встаёт на страницу после возврата отсюда — прокрутка следующим кадром
  if (!options.id && listTop) requestAnimationFrame(() => window.scrollTo(0, listTop));

  return {
    node, update, select, cards,
    current: () => (isOpen() ? cards().find((card) => idOf(card) === shown) ?? null : null),
    nextOpen: (id) => {
      const all = cards();
      const at = all.findIndex((card) => idOf(card) === id);
      return idOf([...all.slice(at + 1), ...all.slice(0, Math.max(at, 0))].find((card) => !card.classList.contains("decided")));
    },
  };
}
