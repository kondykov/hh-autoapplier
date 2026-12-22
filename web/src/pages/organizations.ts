// Организации (#189): компании из своих вакансий и досье о них. Собирает его сервер по открытым страницам или Gemini поиском Google (engine). Компания — в адресе: ?name=, поиск — ?q=
// По условиям Google ответ с его поиском показывается без правок, рядом с подсказками поиска и только тому, кто его запросил
import { api, del, post } from "../api/http";
import type { Organization, OrganizationItem, OrganizationProfile, Organizations } from "../api/types";
import { date, STATUSES } from "../format";
import { path, type Route } from "../router";
import { act, app, readOnly } from "../state";
import { Button, Callout, Caption, Card, Confirm, el, EmptyState, Form, Meta, Note, PageHead, Pre, safeUrl, SandboxFrame, StackTable, Toolbar, type Child } from "@hh-autoapplier/ui";

const SUB = "Компании из ваших вакансий. Досье собирается по кнопке: по карточке на hh.ru, сайту компании и вакансиям, со ссылками на источники.";

export async function organizations(route: Route): Promise<Child> {
  // Досье видит только тот, кто его запросил: чужих здесь нет и у администратора
  if (readOnly()) return [PageHead("Организации", SUB), EmptyState("Досье других пользователей не показываются.")];
  const name = route.query.get("name")?.trim();
  return name ? organization(name) : list(route.query.get("q")?.trim() ?? "");
}

// ── Список ────────────────────────────────────────────────────────────
async function list(q: string): Promise<Child> {
  const data = await api<Organizations>(`/api/organizations?${new URLSearchParams({ q })}`);
  const input = el("input", { type: "search", value: q, placeholder: "Название компании", "aria-label": "Название компании", maxLength: 300 });
  const submit = Button("Найти", { kind: "primary", type: "submit" });
  const search = Form({ submit, className: "", onSubmit: () => app.navigate(path("organizations", { q: input.value.trim() })) }, Toolbar([input, submit]));
  const known = data.items.some((i) => i.name.toLowerCase() === q.toLowerCase());

  return [
    PageHead("Организации", SUB),
    data.configured
      ? Meta([data.model || el("a", { href: path("llm", {}, "models"), textContent: "выбрать модель" }), `досье сегодня: ${data.usedToday}${data.dailyLimit ? ` из ${data.dailyLimit}` : ""}`])
      : Note(`${notConfigured(data.engine)} Собранные досье доступны.`),
    search,
    // Компании может не быть в вакансиях — досье собирается и о ней
    q && !known ? el("p", {}, el("a", { href: organizationPath(q), textContent: `Открыть «${q}»` }), " — такой компании в ваших вакансиях нет, но досье собрать можно.") : null,
    data.items.length ? Card({}, StackTable(
      [{ title: "Компания" }, { title: "Вакансий", num: true }, { title: "Откликов", num: true }, { title: "Досье" }], data.items.map(row)),
    data.total > data.items.length ? el("p", { className: "muted small", textContent: `Показано ${data.items.length} из ${data.total} — уточните название` }) : null)
      : q ? null : EmptyState("Компаний пока нет: они появятся вместе с вакансиями. Можно ввести название в поиске."),
  ];
}

const row = (o: OrganizationItem) => [
  el("a", { href: organizationPath(o.name), textContent: o.name }), o.vacancies, o.applied,
  o.researchedAt ? `от ${date(o.researchedAt)}` : el("span", { className: "muted", textContent: "нет" }),
];

const notConfigured = (engine: Organization["engine"]) => engine === "google"
  ? "Поиск не настроен: нужно подключение Gemini на сервере." : "Досье выключены, или на сервере не настроена модель.";

export const organizationPath = (name: string) => path("organizations", { name });

// Ссылка с карточки вакансии; у чужих данных её нет — досье у каждого своё
export const companyLink = (company: string | null | undefined): HTMLElement | null =>
  company && !readOnly() ? Meta([el("a", { href: organizationPath(company), textContent: "О компании" })]) : null;

// ── Компания ──────────────────────────────────────────────────────────
async function organization(name: string): Promise<Child> {
  const o = await api<Organization>(`/api/organizations/profile?${new URLSearchParams({ name })}`);
  const here = location.href;
  const research = Button(o.profile ? "Обновить досье" : "Собрать досье", { kind: o.profile ? undefined : "primary", disabled: !o.configured,
    title: o.configured ? "Одно досье дневного лимита" : notConfigured(o.engine),
    onClick: async () => {
      wait.hidden = false;
      const done = await act(() => post<OrganizationProfile>("/api/organizations/research", { name: o.name }), `Досье «${o.name}» собрано`);
      wait.hidden = true;
      // Поиск долгий: пока он шёл, могли открыть другой раздел
      if (done && location.href === here) await app.render();
    } });
  const wait = el("p", { className: "muted", hidden: true, role: "status", textContent: "Собираю сведения — обычно до пары минут. Страницу можно закрыть: досье сохранится." });
  const remove = o.profile ? Button("Удалить", { kind: "danger", onClick: async () => {
    if (await Confirm({ title: `Удалить досье «${o.name}»?`, text: "Собрать заново — ещё один запрос лимита.", confirm: "Удалить", kind: "danger" }))
      await act(() => del(`/api/organizations/profile?${new URLSearchParams({ name: o.name })}`), () => { void app.render(); return `Досье «${o.name}» удалено`; });
  } }) : null;

  return [
    el("p", {}, el("a", { href: path("organizations"), textContent: "← Все организации" })),
    PageHead(o.name),
    Toolbar([research, remove]),
    wait,
    o.configured ? null : Note(notConfigured(o.engine)),
    o.profile ? profileCards(o.profile) : EmptyState("Досье ещё нет."),
    o.vacancies.length ? Card({ title: `Ваши вакансии (${o.vacancies.length})` }, StackTable([{ title: "Вакансия" }, { title: "Регион" }, { title: "Статус" }],
      o.vacancies.map((v) => [el("a", { href: safeUrl(v.url), target: "_blank", rel: "noopener", textContent: v.title }), v.area, STATUSES[v.status] ?? v.status]))) : null,
  ];
}

function profileCards(p: OrganizationProfile): Child {
  return [
    Card({}, Meta([`собрано ${date(p.researchedAt)}`, p.model]),
      Callout("Ответ модели по найденным страницам, номера в скобках — источники. Важное проверяйте по источникам."),
      sections(p.text).map((s) => [s.title ? Caption(s.title) : null, Pre(s.text)]),
      p.suggestionsHtml ? SandboxFrame(p.suggestionsHtml, { label: "Подсказки поиска Google" }) : null),
    Card({ title: `Источники (${p.sources.length})` },
      el("ol", {}, p.sources.map((s) => el("li", {}, el("a", { href: safeUrl(s.url), target: "_blank", rel: "noopener noreferrer", textContent: s.title }))))),
  ];
}

// Разделы ответа по строкам «## Заголовок»; текст без заголовка — раздел без названия. Слова ответа не меняются
export function sections(text: string): { title: string | null; text: string }[] {
  const result: { title: string | null; lines: string[] }[] = [{ title: null, lines: [] }];
  for (const line of text.split("\n")) {
    const heading = /^#{1,6}\s*(.+?)\s*$/.exec(line);
    if (heading) result.push({ title: heading[1].replace(/^\*+|[*:]+$/g, ""), lines: [] });
    else result[result.length - 1].lines.push(line);
  }
  return result.map((s) => ({ title: s.title, text: s.lines.join("\n").trim() })).filter((s) => s.title || s.text);
}
