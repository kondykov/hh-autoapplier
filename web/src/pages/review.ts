// Ручная проверка (#25, #58): вакансии, в которых LLM сомневается, и анкеты с текстовыми ответами LLM.
// «Одобрить» — в очередь с письмом и ответами из полей, «Отклонить» — пропуск с причиной
import { api, post, Unauthorized } from "../api/http";
import type { Question, Vacancy } from "../api/types";
import { isManual, responses, salary, sourcePill, vacancyRegions } from "../format";
import type { WatchView } from "../live-refresh";
import { companyLink } from "./organizations";
import { path, type Route } from "../router";
import { act, app, readOnly, scoped, setStatus } from "../state";
import { Actions, Button, Callout, Card, CardTop, Disclosure, el, Facts, Icon, KeyHints, Meta, nodes, PageHead, Paper, Pill, Pre, Progress, Result, safeUrl, type Child } from "@hh-autoapplier/ui";
import { answerField } from "./answer-field";
import { liveField } from "./live-vacancy-list";
import { bindReviewKeys, REVIEW_KEY_HINTS } from "./review-keys";
import { letterRequestLine, letterRequestsBlock, rejectionsBlock, rejectionsPill, vacancyPath } from "./vacancies";
import { rejectionsText, vacancySplit } from "./vacancy-split";

export async function review(route: Route, watch: WatchView): Promise<Child> {
  const endpoint = scoped("/api/vacancies?status=Review&take=200");
  const load = async (signal?: AbortSignal) =>
    (await api<Vacancy[]>(endpoint, { signal, cache: "no-store" })).sort((a, b) => b.score - a.score);
  const items = await load();
  const split = vacancySplit({ id: route.query.get("id") ?? undefined, link: (id) => path("review", { id }), card: (v) => reviewCard(v, next), score: (v) => v.score,
    // Почему письмо ждёт человека; прошлые отказы работодателя — меткой в карточке
    note: (v) => {
      const why = v.statusReason ?? v.llmReason ?? (v.questions?.length ? "анкета" : rejectionsText(v));
      // Общее начало причины в списке лишнее: места на две строки
      return why ? { text: why.replace(/^(?:LLM сомневается: |письмо: проверить — )/, ""), tone: "warn", icon: "alert" } : { text: "без замечаний", icon: "check" };
    },
    head: (cards) => {
      const done = cards.filter((card) => card.classList.contains("decided")).length;
      return cards.length ? [el("div", { className: "queue-head" }, el("h3", { textContent: "Очередь" }), el("span", { textContent: `осталось ${cards.length - done}` })), Progress(done, cards.length)] : null;
    },
    empty: "Все письма разобраны. Новые появятся, когда робот найдёт подходящие вакансии.", keepDecided: true });
  split.node.classList.add("letters");
  // К следующей нерешённой; фокус — на её карточку, чтобы клавиши и чтение с экрана продолжили с неё
  const open = (id: string | undefined) => {
    if (!id) return;
    split.select(id);
    split.current()?.focus({ preventScroll: true });
  };
  const next: NextReview = { has: (id) => split.nextOpen(id) !== undefined, open: (id) => open(split.nextOpen(id)) };
  const summary = (count: number) =>
    count ? `Ждут решения: ${count}. Письмо и ответы анкеты можно поправить прямо здесь.` : "Сейчас ничего не ждёт решения.";
  const hints = readOnly() ? undefined : KeyHints(REVIEW_KEY_HINTS, { label: "Клавиши проверки" });
  const head = nodes(PageHead("Письма", summary(items.length), hints));
  const subtitle = head[0] instanceof HTMLElement && hints
    ? head[0].querySelector(".muted")
    : head[1] instanceof HTMLElement ? head[1] : null;
  if (hints) {
    hints.hidden = !items.length;
    bindReviewKeys({ root: split.node, cards: split.cards, current: split.current, select: (card) => open(card.dataset.liveVacancy), next: (card) => next.open(card.dataset.liveVacancy!) });
  }
  split.update(items);
  let count = items.length;
  watch(async (signal) => {
    const fresh = await load(signal);
    signal.throwIfAborted();
    const changed = split.update(fresh);
    if (fresh.length === count) return changed;
    count = fresh.length;
    if (subtitle) subtitle.textContent = summary(count);
    if (hints) hints.hidden = !count;
    return true;
  });
  return [head, split.node];
}

// Переход к следующей нерешённой вакансии от этой
interface NextReview {
  has: (id: string) => boolean;
  open: (id: string) => void;
}

// Ответ поля совпадает с ответом LLM: текст — без пробелов по краям, варианты — тем же набором
const sameAnswer = (value: string[], q: Question) => q.type === "Text"
  ? (value[0] ?? "") === q.answer.join("\n").trim()
  : value.length === q.answer.length && value.every((x) => q.answer.includes(x));

function reviewCard(v: Vacancy, next: NextReview): HTMLElement {
  const awaitsLetter = v.letterRequestsState === "Found" || v.letterRequestsState === "Failed";
  const letter = el("textarea", { value: v.coverLetter ?? "", disabled: readOnly(),
    placeholder: awaitsLetter ? "LLM ещё не написала письмо. Без письма одобрить нельзя: шаблон расширения не ответит на просьбы работодателя." : "LLM ещё не написала письмо. Напишите своё или одобрите без письма — "
      + (isManual(v) ? "LLM допишет его к вашему отклику." : "расширение возьмёт шаблон.") });
  letter.id = `letter-${v.id}`;
  letter.dataset.key = "letter";
  liveField(letter, "letter");
  const reason = el("input", { placeholder: "Причина отказа (необязательно)", "aria-label": "Причина отказа" });
  liveField(reason, "reason");
  const result = Result();
  // Ответы LLM на анкету (#58) — в полях: уходят работодателю от имени кандидата. Правится каждый вопрос (#115):
  // текст — полем, один вариант — списком, несколько — галочками. Нераспознанный вопрос (Unknown) — только показ
  const questions = v.questions ?? [];
  const answered = questions.some((q) => q.answer.length);
  const answerFields = questions.map((q, i) => {
    const field = answered ? answerField(q, `answer-${v.id}-${i}`) : null;
    const matching = questions.slice(0, i).filter((other) => other.type === q.type && other.question === q.question).length;
    field?.inputs.forEach((input) => liveField(input, JSON.stringify([q.type, q.question, matching,
      input instanceof HTMLInputElement && input.type === "checkbox" ? input.value : q.options, input.id.endsWith("-own")])));
    return field;
  });
  const fields = () => [letter, ...answerFields.flatMap((f) => f?.inputs ?? [])];

  // Новые кодовые слова сервер вписывает сам, кнопка — для просьб, извлечённых до #249. Значения из профиля — по кнопке после его заполнения
  const resolveRequests = (confirmCodeWords: number[]) => act(() => post<Vacancy>(vacancyPath(v, "letter-requests/resolve"), { confirmCodeWords }),
    (updated) => { node.replaceWith(reviewCard({ ...updated, employerRejections: v.employerRejections }, next)); return `«${v.title}»: письмо обновлено`; });
  const requestRows = (v.letterRequests ?? []).map((r, i) => {
    if (readOnly() || r.closed || r.type !== "CodeWord" || !r.value) return letterRequestLine(r);
    return el("div", {}, letterRequestLine(r), Actions([Button(`Вставить слово «${r.value}»`, { onClick: () => resolveRequests([i]) })]));
  });
  const needsProfile = (v.letterRequests ?? []).some((r) => !r.closed && (r.type === "Salary" || r.type === "TestTask"));
  const refresh = needsProfile && !readOnly() && v.letterRequestsState === "Found" ? Button("Подставить из профиля", { onClick: () => resolveRequests([]) }) : null;

  // Просьбы без ответа, а в профиль дописали ссылку или факты: LLM пишет письмо и ответы заново. Правка человека не затирается
  const rewrite = v.letterRequestsState === "Found" && v.coverLetter && v.coverLetterModel !== "manual" && !readOnly()
    ? Button("Написать письмо заново", { icon: "llm", onClick: () => act(
      () => post<{ written: number; stoppedBy: string | null }>(`/api/llm/letters/${encodeURIComponent(v.id)}/rewrite`),
      (r) => r.written ? `«${v.title}»: письмо написано, ответы на просьбы появятся в течение пары минут` : `«${v.title}»: письмо не написано${r.stoppedBy ? `: ${r.stoppedBy}` : ""}`) }) : null;

  // Карточка после решения остаётся на месте с итогом: если убрать её, следующая подъедет под курсор и лишний клик решит за неё
  async function decide(body: object, done: string) {
    node.setAttribute("aria-busy", "true");
    approve.disabled = decline.disabled = reason.disabled = true;
    fields().forEach((f) => (f.disabled = true));
    try {
      await post(vacancyPath(v, "review"), body);
      Card.decide(node);
      result.textContent = done;
      const outcome = el("div", { className: "actions outcome" }, result, next.has(v.id) ? Button("Следующая →", { onClick: () => next.open(v.id) }) : null);
      node.append(outcome);
      setStatus(`«${v.title}»: ${done}. Без решения: ${document.querySelectorAll("#view article.card:not(.decided)").length}`);
      // Клавишами уже ушли к следующей — тогда страницу не двигать
      if (!node.hidden) outcome.scrollIntoView?.({ block: "nearest" });
    } catch (e) {
      if (e instanceof Unauthorized) app.showLogin();
      setStatus(`«${v.title}»: ${(e as Error).message}`, true);
      approve.disabled = decline.disabled = reason.disabled = false;
      fields().forEach((f) => (f.disabled = false));
    } finally {
      node.removeAttribute("aria-busy");
    }
  }

  // Письмо уходит, только если его поправили: иначе остаётся письмо LLM с её моделью.
  // Ответы анкеты — все по порядку вопросов, если поправлен хоть один; вариант не из списка или пустой выбор сервер отклонит (409)
  const approve = Button("Одобрить", { kind: "primary", icon: "check", keys: "A", onClick: () => {
    const text = letter.value.trim();
    const edited = answerFields.some((f, i) => f && !sameAnswer(f.value(), questions[i]));
    const answers = edited ? questions.map((q, i) => answerFields[i]?.value() ?? q.answer) : null;
    void decide({ approve: true, coverLetter: text && text !== (v.coverLetter ?? "").trim() ? text : null, answers }, isManual(v) ? "одобрено, ждёт вашего отклика" : "одобрено, в очереди");
  } });
  const decline = Button("Отклонить", { icon: "x", keys: "X", onClick: () => { void decide({ approve: false, reason: reason.value.trim() || null }, "отклонено"); } });

  approve.dataset.key = "approve";
  decline.dataset.key = "decline";
  const onSite = responses(v);
  // tabIndex -1 — фокус на карточку переходит клавишами J/K и после решения
  const node = Card({ as: "article", tabIndex: -1, className: "letter-card",
    head: CardTop({ score: v.score, sub: [v.company, vacancyRegions(v)].filter(Boolean).join(" · "), aside: salary(v) ?? "зарплата не указана",
      title: el("h2", {}, el("a", { href: safeUrl(v.url), target: "_blank", rel: "noopener", textContent: v.title, title: "Открыть вакансию" })),
      pills: [sourcePill(v), rejectionsPill(v), v.hasTest ? Pill("есть тест") : null] }) },
  el("div", { className: "letter-main" },
    Callout(v.statusReason ?? v.llmReason ?? "LLM сомневается"),
    v.letterRequestsState === "Failed" ? letterRequestsBlock(v) : null,
    requestRows.length ? Disclosure(`Просьбы к письму (${requestRows.length})`, [requestRows, refresh || rewrite ? Actions([refresh, rewrite]) : null], { open: true }) : null,
    Paper([Icon("pencil"), el("label", { for: letter.id, textContent: readOnly() ? "Письмо" : "Письмо: текст можно править прямо здесь" })],
      v.coverLetterModel ? (v.coverLetterModel === "manual" ? "ваше" : v.coverLetterModel) : null, letter),
    questions.length ? Disclosure(`Анкета (${questions.length})`,
      questions.map((q, i) => {
        const f = answerFields[i];
        return f
          ? el("div", { className: "reason" }, f.label, q.remembered ? Meta("Из сохранённых: вы уже одобряли этот ответ") : null, f.node)
          : el("div", { className: "reason" }, el("b", { textContent: q.question }), el("br"), q.answer.length ? q.answer.join("; ") : "ответа нет");
      }), { open: answered }) : null,
    // Причина — отдельной строкой: на телефоне кнопки закреплены внизу экрана без неё
    readOnly() ? null : [reason, el("div", { className: "decide" }, decline, approve)]),
  el("div", { className: "letter-side" },
    Facts([["Формат", v.workFormat], ["Опыт", v.workExperience], onSite && ["Откликов", onSite.text, onSite.title], ["Резюме", v.resumeProfile], ["Поиск", v.searchName], ["Стек", v.stack?.join(", ")]]),
    companyLink(v.company),
    rejectionsBlock(v),
    Disclosure("Описание вакансии", Pre(v.description || "описания нет"), { open: !window.matchMedia?.("(max-width: 720px)").matches })));
  node.dataset.liveVacancy = v.id;
  return node;
}
