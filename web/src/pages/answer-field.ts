// Поле ответа на вопрос анкеты: текст — полем, один вариант — списком, несколько — галочками.
// Общее для «Проверки» и сохранённых ответов в «Кандидате»
import type { Question } from "../api/types";
import { options } from "../format";
import { readOnly } from "../state";
import { el } from "@hh-autoapplier/ui";

export interface AnswerField {
  label: HTMLElement;
  node: HTMLElement;
  // Что выключать на время запроса
  inputs: (HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement)[];
  // Ответ для API
  value: () => string[];
}

// Поле своего текста к варианту (#202): видно, пока вариант выбран
function ownTextField(q: Question, id: string) {
  const prefix = `${q.ownOption}: `;
  const written = q.ownOption ? q.answer.find((a) => !q.options.includes(a) && a.startsWith(prefix)) : undefined;
  const input = el("textarea", { className: "short", id: `${id}-own`, value: written?.slice(prefix.length) ?? "", disabled: readOnly(),
    placeholder: "Свой текст: без него ответ не примется", "aria-label": `${q.question}: ${q.ownOption}` });
  return {
    input,
    chosen: written !== undefined,
    show: (on: boolean) => { input.hidden = !on; },
    // Без текста уходит один вариант — сервер отклонит его с объяснением
    answer: () => (input.value.trim() ? prefix + input.value.trim().replace(/\s+/g, " ") : q.ownOption!),
  };
}

// Поле ответа на вопрос анкеты; null — вопрос не распознан
export function answerField(q: Question, id: string): AnswerField | null {
  const label = el("label", { className: "field", for: id, textContent: q.question });
  if (q.type === "Text") {
    const input = el("textarea", { className: "short", value: q.answer.join("\n"), id, disabled: readOnly(), "aria-label": q.question });
    return { label, node: input, inputs: [input], value: () => [input.value.trim()] };
  }
  if (q.type === "Radio") {
    const select = el("select", { id, disabled: readOnly(), "aria-label": q.question }, options([["", "— не выбрано —"], ...q.options.map((o): [string, string] => [o, o])]));
    select.value = q.options.includes(q.answer[0]) ? q.answer[0] : "";
    if (q.ownOption) {
      const own = ownTextField(q, id);
      if (own.chosen) select.value = q.ownOption;
      const isOwn = () => select.value === q.ownOption;
      own.show(isOwn());
      select.addEventListener("change", () => own.show(isOwn()));
      return { label, node: el("div", {}, select, own.input), inputs: [select, own.input],
        value: () => (isOwn() ? [own.answer()] : select.value ? [select.value] : []) };
    }
    return { label, node: select, inputs: [select], value: () => (select.value ? [select.value] : []) };
  }
  if (q.type === "Checkbox") {
    const boxes = q.options.map((o, k) => el("input", { type: "checkbox", id: `${id}-${k}`, value: o, checked: q.answer.includes(o), disabled: readOnly() }));
    const node = el("div", { role: "group", "aria-label": q.question },
      boxes.map((b) => el("div", {}, b, " ", el("label", { for: b.id, textContent: b.value }))));
    const ownBox = q.ownOption ? boxes.find((b) => b.value === q.ownOption) : undefined;
    if (ownBox) {
      const own = ownTextField(q, id);
      if (own.chosen) ownBox.checked = true;
      own.show(ownBox.checked);
      ownBox.addEventListener("change", () => own.show(ownBox.checked));
      node.append(own.input);
      return { label: el("span", { className: "field-title", textContent: q.question }), node, inputs: [...boxes, own.input],
        value: () => boxes.filter((b) => b.checked).map((b) => (b === ownBox ? own.answer() : b.value)) };
    }
    return { label: el("span", { className: "field-title", textContent: q.question }), node, inputs: boxes, value: () => boxes.filter((b) => b.checked).map((b) => b.value) };
  }
  return null;
}
