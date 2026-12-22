// Кандидат (#128, бывший раздел «Резюме»): профиль кандидата и профили резюме
import { api, del, put } from "../api/http";
import type { Profile, Resume, SavedAnswer } from "../api/types";
import { date, lines, options } from "../format";
import { act, app, readOnly, scoped } from "../state";
import { Actions, Button, Card, Disclosure, el, Field, Form, FormGrid, Meta, PageHead, Toolbar, type Child } from "@hh-autoapplier/ui";
import { answerField } from "./answer-field";

export async function candidate(): Promise<Child> {
  const [items, profile, answers] = await Promise.all([api<Resume[]>(scoped("/api/resumes")), api<Profile>(scoped("/api/profile")),
    api<SavedAnswer[]>(scoped("/api/profile/answers"))]);
  const list = items.map((r) => resumeForm(r));
  if (!readOnly()) list.push(resumeForm(null));
  return [
    PageHead("Кандидат", "Профиль кандидата — общий для всех резюме. Профили резюме: «совпадение» — часть названия резюме на hh.ru, по ней расширение выбирает резюме. Описание и шаблон письма читает LLM."),
    candidateForm(profile),
    savedAnswers(answers),
    list,
  ];
}

type SkillRow = HTMLElement & { read(): { skill: string; facts: string } };

// Профиль кандидата (#35): общая часть и факты по навыкам — общие для всех резюме.
// Под вакансию LLM получает общую часть и факты только по навыкам этой вакансии
function candidateForm(profile: Profile): HTMLFormElement {
  const general = el("textarea", { value: profile.general ?? "", disabled: readOnly(),
    placeholder: "Уровень, стаж, формат работы, город, языки, пожелания" });
  // Для ответов на просьбы работодателя (#72): LLM их не получает, в письмо дописывает сервер
  const desiredSalary = el("input", { type: "number", min: "1", step: "1", value: profile.desiredSalaryRub ?? "", disabled: readOnly(), placeholder: "Например, 150000", "aria-label": "Желаемая зарплата на руки, ₽" });
  const readyForTest = el("select", { disabled: readOnly(), "aria-label": "Готовность к тестовому заданию" }, options([["", "не указано"], ["true", "да"], ["false", "нет"]]));
  readyForTest.value = profile.readyForTestTask == null ? "" : String(profile.readyForTestTask);
  const rows = el("div");

  function skillRow(s = { skill: "", facts: "" }): SkillRow {
    const skill = el("input", { value: s.skill, placeholder: "Навык, синонимы через «/»: EF Core / Entity Framework", "aria-label": "Навык", disabled: readOnly() });
    const facts = el("textarea", { value: s.facts, placeholder: "Где применял, сколько, что делал, цифры", "aria-label": "Факты", disabled: readOnly() });
    skill.style.width = "100%";
    skill.style.marginBottom = "6px";
    const row = Card({ tight: true }, skill, facts, readOnly() ? null : Actions([Button("Убрать", { kind: "danger", onClick: () => row.remove() })])) as SkillRow;
    row.read = () => ({ skill: skill.value.trim(), facts: facts.value.trim() });
    return row;
  }

  rows.append(...profile.skills.map((s) => skillRow(s)));
  if (!readOnly() && profile.skills.length === 0) rows.append(skillRow());

  const add = Button("+ Навык", { onClick: () => rows.append(skillRow()) });
  const save = Button("Сохранить профиль", { kind: "primary", type: "submit" });
  return Form({ submit: save, onSubmit: () => act(() => put<Profile>("/api/profile", { general: general.value.trim() || null,
    skills: [...rows.children].map((r) => (r as SkillRow).read()),
    desiredSalaryRub: desiredSalary.value ? Number(desiredSalary.value) : null,
    readyForTestTask: readyForTest.value === "" ? null : readyForTest.value === "true" }),
  (saved) => { void app.render(); return `Профиль кандидата сохранён: навыков ${saved.skills.length}`; }) },
  el("h2", { textContent: "Профиль кандидата" }),
  el("p", { className: "muted", textContent: "Общий для всех резюме. В письмо, оценку, ответы анкет и разбор ответов LLM получает общую часть и факты только по навыкам вакансии. Пишите только то, что было: это уходит работодателю от вашего имени." }),
  Field("Общая часть", general, { stacked: true }),
  Field("Желаемая зарплата на руки, ₽", desiredSalary, { stacked: true }),
  Field("Готов к тестовому заданию", readyForTest, { stacked: true }),
  el("p", { className: "muted", textContent: "Эти два поля LLM не получает: сервер дописывает их к письму, только если работодатель просит. Пусто — отклик с такой просьбой уйдёт на проверку." }),
  el("label", { className: "field", textContent: `Факты по навыкам (${profile.skills.length})` }), rows,
  readOnly() ? null : [Actions([add], { flush: true }), Toolbar([save], { after: true })]);
}

// Сохранённые ответы анкет (#205): пополняются на «Проверке», здесь — поправить, подтвердить устаревший или забыть
function savedAnswers(answers: SavedAnswer[]): HTMLElement {
  return Card({ title: "Сохранённые ответы анкет" },
    el("p", { className: "muted", textContent: "Ответы, которые вы одобрили на «Проверке»: на такой же вопрос другого работодателя подставляются они, а не ответ LLM. Вопросы о самой компании или вакансии не запоминаются. Срок ответа — 180 дней, о зарплате и датах — 30." }),
    answers.length ? Disclosure(`Ответы (${answers.length})`, answers.map(savedAnswerForm), { open: answers.some((a) => a.stale) })
      : el("p", { className: "muted", textContent: "Пока пусто: ответы появятся после первой одобренной анкеты." }));
}

function savedAnswerForm(a: SavedAnswer): HTMLElement | null {
  const field = answerField(a, `saved-${a.id}`);
  if (!field) return null;
  const save = Button(a.stale ? "Подтвердить" : "Сохранить", { kind: "primary", type: "submit" });
  const forget = Button("Забыть", { kind: "danger", onClick: () => act(() => del(`/api/profile/answers/${a.id}`), () => { form.remove(); return "Ответ забыт"; }) });
  const form = Form({ className: "card tight", submit: save, onSubmit: () => act(() => put<SavedAnswer>(`/api/profile/answers/${a.id}`, { answer: field.value() }),
    (saved) => { form.replaceWith(...[savedAnswerForm(saved)].filter((node) => node !== null)); return "Ответ сохранён"; }) },
  field.label, field.node,
  Meta(a.stale ? `Устарел: подтверждён ${date(a.confirmedAt)}. Пока не подтвердите, отвечает LLM` : `Подтверждён ${date(a.confirmedAt)}`),
  readOnly() ? null : Actions([save, forget]));
  return form;
}

function resumeForm(r: Resume | null): HTMLFormElement {
  const inputs = {
    name: el("input", { value: r?.name ?? "", required: true }),
    match: el("input", { value: r?.match ?? "", required: true }),
    keywords: el("input", { value: (r?.keywords ?? []).join(", ") }),
    summary: el("textarea", { value: r?.summary ?? "" }),
    letterTemplate: el("textarea", { value: r?.letterTemplate ?? "" }),
  };
  if (readOnly()) Object.values(inputs).forEach((i) => (i.disabled = true));

  const save = Button(r ? "Сохранить" : "Добавить", { kind: "primary", type: "submit" });
  return Form({ submit: save, onSubmit: () => act(() => put<Resume>("/api/resumes", {
    name: inputs.name.value.trim(), match: inputs.match.value.trim(), keywords: lines(inputs.keywords.value),
    summary: inputs.summary.value.trim() || null, letterTemplate: inputs.letterTemplate.value.trim() || null,
  }), (saved) => { void app.render(); return `Резюме «${saved.name}» сохранено`; }) },
  el("h2", { textContent: r ? r.name : "Новый профиль резюме" }),
  FormGrid(
    Field("Название", inputs.name), Field("Совпадение", inputs.match), Field("Ключевые слова", inputs.keywords),
    Field("Описание для LLM", inputs.summary, { wide: true }), Field("Шаблон письма", inputs.letterTemplate, { wide: true })),
  readOnly() ? null : Toolbar([save], { after: true }));
}
