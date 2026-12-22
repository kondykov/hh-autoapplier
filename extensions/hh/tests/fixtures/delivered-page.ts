// «Резюме доставлено» и письмо вдогонку (#201): собрано по скриптам hh.ru 2026-12-22, вживую не снималось.
// Форма письма появляется после нажатия «Приложить сопроводительное», кнопка отправки связана с ней атрибутом form
export const DELIVERED_BLOCK = `
<div data-qa="card"><h2>Резюме доставлено</h2><p>Связаться с работодателем можно в чате</p>
<button type="button" data-qa="responded-success-attach-cover-letter"><span>Приложить сопроводительное письмо</span></button></div>`;

const LETTER_FORM = `
<form id="cover-letter-ai-1" action="/applicant/vacancy_response/edit_ajax">
<div data-qa="textarea-native-wrapper"><textarea name="text" data-qa="vacancy-response-popup-form-letter-input"></textarea><pre></pre></div></form>
<button type="submit" form="cover-letter-ai-1" data-qa="vacancy-response-letter-submit">Отправить</button>`;

const SENT = '<div data-qa="cover-letter-after-send">Сопроводительное письмо отправлено</div>';

// Возвращает отправленные письма
export function renderDelivered(opts: { offerLetter?: boolean } = {}): string[] {
  const sent: string[] = [];
  document.body.innerHTML = `<main id="page"></main>`;
  const page = document.getElementById("page")!;
  page.innerHTML = opts.offerLetter === false ? "<h2>Резюме доставлено</h2>" : DELIVERED_BLOCK;
  page.querySelector('[data-qa="responded-success-attach-cover-letter"]')?.addEventListener("click", () => {
    const holder = document.createElement("div");
    holder.innerHTML = LETTER_FORM;
    page.append(holder);
    holder.querySelector("button")!.addEventListener("click", (e) => {
      e.preventDefault();
      sent.push(holder.querySelector("textarea")!.value);
      page.innerHTML = `<h2>Резюме доставлено</h2>${SENT}`;
    });
  });
  return sent;
}
