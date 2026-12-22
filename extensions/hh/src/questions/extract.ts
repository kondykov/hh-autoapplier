import { SELECTORS } from "../core/selectors";
import { normalizeText, qs, qsa } from "../dom/query";

export type QuestionType = "radio" | "checkbox" | "textarea" | "input" | "unknown";

export interface CollectedQuestion {
  question: string;
  type: QuestionType;
  options: string[];
  answer: string;
  // Вариант из options, к которому нужен свой текст (#202)
  ownOption?: string;
}

const OWN_OPTION_TEXT = /^(свой вариант|другое|другой вариант|свой ответ)(?![а-яё])/i;

// Пункт «Свой вариант»: точный признак hh.ru — value="open"; без него — подпись, если в вопросе есть поле для текста
export function ownOptionLabel(body: Element): HTMLElement | null {
  const labels = qsa<HTMLElement>(SELECTORS.taskOption, body);
  const marked = labels.find((l) => qs(SELECTORS.taskOwnInput, l));
  if (marked) return marked;
  if (!qs(SELECTORS.taskOwnField, body)) return null;
  return labels.find((l) => OWN_OPTION_TEXT.test(optionText(l))) ?? null;
}

export const optionText = (label: Element) => normalizeText(qs(SELECTORS.taskOptionText, label)?.textContent);

function typeOf(body: Element): QuestionType {
  if (qs('input[type="radio"]', body)) return "radio";
  if (qs('input[type="checkbox"]', body)) return "checkbox";
  if (qs("textarea", body)) return "textarea";
  if (qs('input[type="text"], input:not([type])', body)) return "input";
  return "unknown";
}

export function extractQuestions(root: ParentNode = document): CollectedQuestion[] {
  return qsa(SELECTORS.taskBody, root).map((body) => {
    const type = typeOf(body);
    const options =
      type === "radio" || type === "checkbox"
        ? qsa('[data-qa="cell-text-content"]', body).map((o) => normalizeText(o.textContent)).filter(Boolean)
        : [];
    const own = options.length ? ownOptionLabel(body) : null;
    const ownOption = own ? optionText(own) : "";
    return {
      question: normalizeText(qs(SELECTORS.taskQuestion, body)?.textContent),
      type,
      options,
      answer: "",
      ...(ownOption ? { ownOption } : {}),
    };
  });
}
