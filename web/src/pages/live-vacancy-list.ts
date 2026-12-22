import { Actions, Button, Callout, Disclosure, el, EmptyState, Pre } from "@hh-autoapplier/ui";
import type { Vacancy } from "../api/types";

type Field = HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement;
type FieldValue = string | boolean;

const initialValues = new WeakMap<Field, FieldValue>();
const valueOf = (field: Field): FieldValue => field instanceof HTMLInputElement && field.type === "checkbox" ? field.checked : field.value;
const setValue = (field: Field, value: FieldValue) => {
  if (typeof value === "boolean" && field instanceof HTMLInputElement) field.checked = value;
  if (typeof value === "string") field.value = value;
};

export function liveField(field: Field, key: string) {
  field.dataset.liveField = key;
  initialValues.set(field, valueOf(field));
}

const fields = (node: HTMLElement) => [...node.querySelectorAll<Field>("[data-live-field]")];
const drafts = (node: HTMLElement) => fields(node).filter((field) => initialValues.get(field) !== valueOf(field));
const vacancyKey = (node: Element) => (node as HTMLElement).dataset.liveVacancy;
const busy = (node: HTMLElement) => node.getAttribute("aria-busy") === "true" || !!node.querySelector('[aria-busy="true"]');

// Подпись без счётчика: «Просьбы к письму (2)» и «(3)» — один и тот же блок
const withoutCount = (text: string | null | undefined) => (text ?? "").replace(/\s*\(\d+\)$/, "");
const blockTitle = (detail: Element) => withoutCount(detail.querySelector("summary")?.textContent);

// Та же кнопка, ссылка или заголовок блока в новой карточке — чтобы фокус не терялся после обновления
const sameControl = (card: HTMLElement, control: HTMLElement) =>
  [...card.querySelectorAll<HTMLElement>("button:not(:disabled), a[href], summary")].find((node) =>
    node.tagName === control.tagName && withoutCount(node.textContent) === withoutCount(control.textContent));

function transferCardState(previous: HTMLElement, next: HTMLElement): boolean {
  const newFields = new Map(fields(next).map((field) => [field.dataset.liveField, field]));
  const changes = drafts(previous);
  if (changes.some((field) => !newFields.has(field.dataset.liveField))) return false;

  for (const field of changes) {
    const updated = newFields.get(field.dataset.liveField)!;
    const draft = valueOf(field);
    const server = valueOf(updated);
    setValue(updated, draft);
    // Поле своего текста показывается по выбору варианта (#202)
    updated.dispatchEvent(new Event("change"));
    // Версия сервера — только если письмо на сервере изменилось, а не любое другое поле вакансии (#186)
    if (field.dataset.liveField === "letter" && typeof server === "string" && server && server !== initialValues.get(field) && server !== draft) {
      const preview = Disclosure("Письмо с сервера", [
        Pre(server),
        Actions([Button("Подставить версию с сервера", { onClick: () => {
          updated.value = server;
          preview.remove();
          updated.focus();
        } })]),
      ]);
      updated.after(preview);
    }
  }

  const disclosures = new Map([...previous.querySelectorAll("details")].map((detail) => [blockTitle(detail), detail.open]));
  for (const detail of next.querySelectorAll("details")) {
    const open = disclosures.get(blockTitle(detail));
    if (open !== undefined) detail.open = open;
  }
  if (previous.classList.contains("current")) next.classList.add("current");
  return true;
}

interface ListOptions {
  empty: string;
  keepDecided?: boolean;
}

// Правки карточки текстом: подпись поля и значение
function draftText(node: HTMLElement): string {
  return drafts(node).map((field) => {
    const label = field.getAttribute("aria-label") ?? field.labels?.[0]?.textContent ?? "";
    const value = valueOf(field);
    return `${label}:\n${typeof value === "boolean" ? (value ? "да" : "нет") : value}`;
  }).join("\n\n");
}

function copyDraftButton(node: HTMLElement): HTMLButtonElement {
  const button = Button("Скопировать черновик", { kind: "primary", onClick: async () => {
    const text = draftText(node);
    try {
      await navigator.clipboard.writeText(text);
      button.textContent = "Скопировано";
    } catch {
      // Буфер обмена недоступен (http без localhost): текст выделен для Ctrl+C
      const notice = button.closest<HTMLElement>("[data-live-draft]")!;
      notice.querySelector("textarea")?.remove();
      const field = el("textarea", { value: text, readOnly: true, "aria-label": "Черновик: скопируйте Ctrl+C" });
      notice.append(field);
      field.focus();
      field.select();
    }
  } });
  return button;
}

function keepDraft(node: HTMLElement, message: string, label: string, discard: () => void) {
  const previous = node.querySelector("[data-live-draft]");
  if (previous) {
    previous.firstChild!.textContent = message;
    const button = previous.querySelector<HTMLButtonElement>("[data-live-discard]")!;
    button.textContent = label;
    button.onclick = discard;
    return;
  }
  const notice = Callout(message);
  notice.dataset.liveDraft = "";
  const close = Button(label, { onClick: discard });
  close.dataset.liveDiscard = "";
  notice.append(Actions([copyDraftButton(node), close]));
  node.prepend(notice);
  for (const button of node.querySelectorAll<HTMLButtonElement>("button"))
    if (!notice.contains(button)) button.disabled = true;
}

// Сопоставляем карточки по id. Меняем только изменившиеся и переносим черновики
// по ключам полей, чтобы не вставить ответ в другой вопрос.
export function liveVacancyList(list: HTMLElement, render: (vacancy: Vacancy) => HTMLElement, options: ListOptions) {
  const versions = new Map<string, string>();
  const keepLocal = (node: HTMLElement) => busy(node) || options.keepDecided && node.classList.contains("decided");

  function card(vacancy: Vacancy) {
    const node = render(vacancy);
    node.dataset.liveVacancy = vacancy.id;
    return node;
  }

  return (items: Vacancy[]): boolean => {
    const previous = [...list.children].filter((node): node is HTMLElement => vacancyKey(node) !== undefined);
    const existing = new Map(previous.map((node) => [vacancyKey(node)!, node]));
    const active = document.activeElement instanceof HTMLElement && list.contains(document.activeElement) ? document.activeElement : null;
    const activeCard = active?.closest<HTMLElement>("[data-live-vacancy]");
    const itemIds = new Set(items.map((item) => item.id));
    const anchor = activeCard ?? previous.find((node) =>
      itemIds.has(node.dataset.liveVacancy!) && node.getBoundingClientRect().bottom > 0);
    const anchorTop = anchor?.getBoundingClientRect().top;
    const selection = active instanceof HTMLTextAreaElement || active instanceof HTMLInputElement
      ? [active.selectionStart, active.selectionEnd, active.selectionDirection] as const : null;
    const next = items.map((vacancy) => {
      const old = existing.get(vacancy.id);
      existing.delete(vacancy.id);
      const version = JSON.stringify(vacancy);
      if (old && (keepLocal(old) || versions.get(vacancy.id) === version && !old.querySelector("[data-live-draft]"))) return old;
      const replacement = card(vacancy);
      if (old && !transferCardState(old, replacement)) {
        keepDraft(old, "Анкета на сервере изменилась. Обновление карточки удалит ваш черновик — скопируйте его, если он нужен.",
          "Обновить карточку", () => {
            versions.set(vacancy.id, version);
            old.replaceWith(replacement);
          });
        return old;
      }
      versions.set(vacancy.id, version);
      return replacement;
    });

    for (const [id, old] of existing) {
      if (keepLocal(old)) {
        next.splice(Math.min(previous.indexOf(old), next.length), 0, old);
      } else if (drafts(old).length) {
        versions.delete(id);
        keepDraft(old, "Карточка вышла из этого списка. Черновик можно скопировать перед закрытием.", "Закрыть карточку", () => {
          old.remove();
          if (!list.children.length) list.append(EmptyState(options.empty));
        });
        next.splice(Math.min(previous.indexOf(old), next.length), 0, old);
      } else {
        versions.delete(id);
      }
    }

    if (previous.length === next.length && next.every((node, i) => node === previous[i]) && list.childElementCount) return false;

    let cursor = list.firstElementChild;
    for (const node of next) {
      if (node !== cursor) list.insertBefore(node, cursor);
      cursor = node.nextElementSibling;
    }
    while (cursor) {
      const remaining = cursor.nextElementSibling;
      cursor.remove();
      cursor = remaining;
    }
    if (!next.length) list.append(EmptyState(options.empty));

    if (active && document.activeElement !== active) {
      const replacement = next.find((node) => vacancyKey(node) === activeCard?.dataset.liveVacancy);
      const focused = active.isConnected ? active : replacement && (fields(replacement).find((field) =>
        field.dataset.liveField === active.dataset.liveField) ?? sameControl(replacement, active) ?? replacement);
      focused?.focus({ preventScroll: true });
      if (selection && (focused instanceof HTMLTextAreaElement || focused instanceof HTMLInputElement) &&
          selection[0] !== null && selection[1] !== null) focused.setSelectionRange(selection[0], selection[1], selection[2] ?? undefined);
    }

    const nextAnchor = next.find((node) => vacancyKey(node) === anchor?.dataset.liveVacancy);
    if (nextAnchor && anchorTop !== undefined) {
      const delta = nextAnchor.getBoundingClientRect().top - anchorTop;
      if (delta) window.scrollBy({ top: delta, behavior: "instant" });
    }
    return true;
  };
}
