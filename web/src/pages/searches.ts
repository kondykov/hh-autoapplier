// Поиски: сервер собирает вакансии по включённым поискам и отбирает по правилам
import { api, del, put } from "../api/http";
import type { Search } from "../api/types";
import { lines, SOURCES } from "../format";
import { act, app, readOnly, scoped } from "../state";
import { Button, Checks, Confirm, el, EmptyState, Field, Form, FormGrid, nodes, PageHead, Switch, Toolbar, type Child } from "@hh-autoapplier/ui";

export async function searches(): Promise<Child> {
  let items = await api<Search[]>(scoped("/api/searches"));
  const editable = !readOnly();
  // Что правится: id поиска, "new" — новый, null — ничего
  let edited: Search["id"] | "new" | null = items.length || !editable ? null : "new";
  const rows = el("div", { className: "search-list" });
  const side = el("div", { className: "search-edit" });
  const root = el("div", { className: "searches" }, rows, side);
  const summary = el("span", { className: "muted" });

  const edit = (id: typeof edited) => {
    edited = id;
    draw();
    if (id !== null) {
      side.querySelector<HTMLElement>("input:not([type=checkbox])")?.focus({ preventScroll: true });
      if (window.matchMedia?.("(max-width: 1100px)").matches) side.scrollIntoView?.({ block: "start" });
    }
  };
  const row = (s: Search) => el("section", { className: s.enabled ? "" : "off", "aria-label": s.name, "aria-current": s.id === edited ? "true" : undefined },
    el("div", { className: "search-top" }, el("h3", { textContent: s.name }),
      Switch(s.enabled, { label: `Поиск «${s.name}» включён`, disabled: !editable, onChange: async (enabled) => {
        const saved = await act(() => put<Search>("/api/searches", { ...s, enabled }), `Поиск «${s.name}» ${enabled ? "включён" : "выключен"}`);
        if (!saved) return false;
        items = items.map((x) => (x.id === s.id ? { ...x, enabled } : x));
        draw();
      } })),
    el("p", {}, sentence(s)),
    Button(editable ? "Изменить" : "Посмотреть", { size: "sm", icon: editable ? "pencil" : undefined, onClick: () => edit(s.id) }));
  function draw() {
    summary.textContent = items.length ? `Включены ${items.filter((s) => s.enabled).length} из ${items.length}` : "";
    rows.replaceChildren(...nodes(items.length ? items.map(row) : EmptyState("Поисков пока нет: добавьте первый, и сервер начнёт собирать вакансии.", { icon: "search" })));
    const current = edited === "new" ? null : items.find((s) => s.id === edited);
    root.classList.toggle("editing", edited !== null);
    side.replaceChildren(...nodes(edited === null ? null : searchForm(current ?? null, () => edit(null))));
  }
  draw();
  return [
    PageHead("Поиски", "Сервер собирает вакансии по включённым поискам раз в час и отбирает по правилам; остальное оценивает LLM.",
      el("div", { className: "vac-tools" }, summary, editable ? Button("Новый поиск", { icon: "plus", onClick: () => edit("new") }) : null)),
    root,
  ];
}

// Самые частые регионы hh.ru; остальные — номером, как в поле «Регион»
const AREAS: Record<string, string> = { 113: "вся Россия", 1: "Москва", 2: "Санкт-Петербург", 88: "Казань", 4: "Новосибирск", 3: "Екатеринбург" };
const joined = (list: string[], last: string) => (list.length > 1 ? `${list.slice(0, -1).join(", ")} ${last} ${list.at(-1)}` : list[0] ?? "");

// Поиск одной фразой: «Ищу C# OR .NET, регион Москва, от 200 000 ₽, удалённо или гибрид, на hh.ru. Не нужны: 1С»
export function sentence(s: Search): Child[] {
  const r = s.rules ?? {};
  const b = (text: string) => el("b", { textContent: text });
  const area = s.area?.trim();
  return [
    "Ищу ", b(s.query),
    area ? [", ", b(area in AREAS ? AREAS[area] : `регион ${area}`)] : ", регион любой",
    r.minSalaryRub ? [", от ", b(`${r.minSalaryRub.toLocaleString("ru-RU")} ₽`)] : null,
    r.allowedFormats?.length ? [", ", b(joined(r.allowedFormats.map((x) => x.toLowerCase()), "или"))] : null,
    ", на ", b(joined((s.sources ?? ["hh"]).map((key) => SOURCES[key]?.name ?? key), "и")), ". ",
    r.excludeKeywords?.length ? ["Не нужны: ", b(r.excludeKeywords.join(", ")), "."] : null,
  ];
}

function searchForm(s: Search | null, close: () => void): HTMLFormElement {
  const r = s?.rules ?? {};
  const inputs = {
    name: el("input", { value: s?.name ?? "", required: true }),
    query: el("input", { value: s?.query ?? "", required: true }),
    area: el("input", { value: s?.area ?? "", placeholder: "113 — Россия, 1 — Москва" }),
    extraParams: el("input", { value: s?.extraParams ?? "", placeholder: "work_format=REMOTE&experience=between3And6" }),
    enabled: el("input", { type: "checkbox", checked: s?.enabled ?? true }),
    includeKeywords: el("input", { value: (r.includeKeywords ?? []).join(", ") }),
    excludeKeywords: el("input", { value: (r.excludeKeywords ?? []).join(", ") }),
    levelKeywords: el("input", { value: (r.levelKeywords ?? []).join(", "), placeholder: "junior, младший", title: "Ищутся только в названии. Отсев — только без опыта или при стажировке, иначе решает LLM" }),
    allowedFormats: el("input", { value: (r.allowedFormats ?? []).join(", "), placeholder: "Удалённо, Гибрид" }),
    minSalaryRub: el("input", { type: "number", value: r.minSalaryRub ?? "" }),
    maxResponses: el("input", { type: "number", min: "1", value: r.maxResponses ?? "", placeholder: "без ограничения", title: "Вакансии, набравшие больше откликов, отсеиваются и уходят из очереди; одобренные вами остаются" }),
    minScore: el("input", { type: "number", value: r.minScore ?? 0 }),
    requireSalary: el("input", { type: "checkbox", checked: !!r.requireSalary }),
    skipWithTest: el("input", { type: "checkbox", checked: !!r.skipWithTest }),
    skipReview: el("input", { type: "checkbox", checked: !!r.skipReview }),
  };
  // Сайты, где искать (#32). Новый поиск — только hh.ru
  const sources = Object.entries(SOURCES).map(([key, { name }]) => ({ key, name,
    input: el("input", { type: "checkbox", checked: (s?.sources ?? ["hh"]).includes(key), disabled: readOnly() }) }));
  if (readOnly()) Object.values(inputs).forEach((i) => (i.disabled = true));

  const save = Button(s ? "Сохранить" : "Добавить", { kind: "primary", type: "submit" });
  const remove = s ? Button("Удалить", { kind: "danger", onClick: async () => {
    if (await Confirm({ title: `Удалить поиск «${s.name}»?`, text: "Сбор по нему прекратится, правила пропадут. Собранные вакансии останутся. Вернуть нельзя.", confirm: "Удалить", kind: "danger" }))
      return act(() => del(`/api/searches/${s.id}`), () => { void app.render(); return `Поиск «${s.name}» удалён`; });
  } }) : null;

  return Form({ submit: save, onSubmit: () => act(() => put<Search>("/api/searches", {
    name: inputs.name.value.trim(), query: inputs.query.value.trim(), area: inputs.area.value.trim() || null,
    extraParams: inputs.extraParams.value.trim() || null, enabled: inputs.enabled.checked,
    sources: sources.filter((x) => x.input.checked).map((x) => x.key),
    rules: {
      includeKeywords: lines(inputs.includeKeywords.value), excludeKeywords: lines(inputs.excludeKeywords.value), levelKeywords: lines(inputs.levelKeywords.value),
      allowedFormats: lines(inputs.allowedFormats.value), minSalaryRub: inputs.minSalaryRub.value ? Number(inputs.minSalaryRub.value) : null,
      maxResponses: inputs.maxResponses.value ? Number(inputs.maxResponses.value) : null,
      minScore: Number(inputs.minScore.value || 0), requireSalary: inputs.requireSalary.checked,
      skipWithTest: inputs.skipWithTest.checked, skipReview: inputs.skipReview.checked,
    },
  }), (saved) => { void app.render(); return `Поиск «${saved.name}» сохранён`; }) },
  el("h2", { textContent: s ? s.name : "Новый поиск" }),
  FormGrid(
    Checks("Сбор", [["Поиск включён", inputs.enabled]]),
    Field("Название", inputs.name), Field("Запрос", inputs.query), Field("Регион hh.ru (area)", inputs.area), Field("Доп. параметры hh.ru", inputs.extraParams),
    Checks("Сайты", sources.map((x) => [x.name, x.input])),
    Field("Нужные слова", inputs.includeKeywords), Field("Исключить слова", inputs.excludeKeywords), Field("Слова уровня (в названии)", inputs.levelKeywords),
    Field("Форматы работы", inputs.allowedFormats), Field("Зарплата от, ₽", inputs.minSalaryRub), Field("Откликов не больше", inputs.maxResponses), Field("Мин. балл", inputs.minScore),
    Checks("Дополнительно", [["Только с зарплатой", inputs.requireSalary], ["Пропускать с тестом", inputs.skipWithTest], ["Без ручной проверки", inputs.skipReview]])),
  readOnly() ? Toolbar([Button("Закрыть", { onClick: close })], { after: true }) : Toolbar([save, Button("Отменить", { onClick: close }), remove], { after: true }));
}
