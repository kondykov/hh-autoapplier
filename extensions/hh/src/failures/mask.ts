// Что остаётся в снимке страницы (#206). Правило — «всё, чего нет в списке, вырезается»: по списку запретов имя, строка резюме
// или кусок письма рано или поздно прошли бы. Остаются только слова интерфейса hh.ru, остальное — «‹N сл.›»

// Основа слова + окончание до семи букв («отклик-нуться»)
const STEMS = `отклик отправ резюме вакан сопроводит письм приложи добав прикреп измен выбра выбер вопрос ответ
  работодател компани обязательн необходим нужно заполн поле поля ошибк ошибо неудал попробу повтор позднее позже снова
  лимит исчерпа превыш суток сутки часов сегодня завтра доставл подтверд робот капч картинк введи символ
  подать подайте созда заявк
  войти войдите вход регистрац парол аккаунт видимост скры недоступ доступ закры откры архив удал чат сообщен переписк
  напиши написать приглашен собеседован отказ просмотр непрочитан прочитан фильтр поиск найти показать показан ещё
  продолж далее назад отмен сохран закро готово загруз обнов страниц ссылк форм кнопк список вариант свой
  услови согла принима тест задани анкет сайт перей помощ телефон почт контакт настройк уведомлен
  обрабатыва проверк провер безопасност запрос временн технич работ сервер соединен интернет заблокир огранич`.split(/\s+/).filter(Boolean);

const WORDS = new Set(`и а в во на не нет но или из за для до по от с со к ко у о об при без под над что как чтобы если это этот эта эту эти этой этого
  вы вас вам ваш ваша ваше ваши мы нас наш он она они его её их был была было были будет можно нельзя уже только все всё всех
  да ок hh ru hh.ru captcha recaptcha smartcaptcha`.split(/\s+/));

// Готовцев, Скрынник, Тестова: слово с большой буквы и окончанием фамилии — не слово интерфейса, даже если основа совпала
const SURNAME = /^\p{Lu}.*(?:[оеё]ва?|[иы]на?|[сц]к(?:ий|ая|ой)|ко|[уюя]к|ник|[ая]н|их|ых|дзе|швили)$/u;

const known = (word: string): boolean => {
  if (SURNAME.test(word)) return false;
  const w = word.toLowerCase();
  return WORDS.has(w) || STEMS.some((s) => w.startsWith(s) && w.length - s.length <= 7);
};

const WORD = /[\p{L}\p{M}][\p{L}\p{M}\p{N}_'’+#-]*(?:[.@][\p{L}\p{N}_-]+)*/gu;
const hidden = (count: number) => `‹${count} сл.›`;
const countWords = (text: string) => text.match(/[^\s]+/g)?.length ?? 0;

export const maskAll = (text: string): string => (text.trim() ? hidden(countWords(text)) : "");

// Слова интерфейса остаются, чужие слова подряд сворачиваются в один счётчик (без длины слов), цифры — «#»
export function maskText(text: string): string {
  const source = text.replace(/\s+/g, " ").trim();
  let out = "";
  let run = 0;
  let last = 0;
  const flush = () => {
    if (run) out += hidden(run);
    run = 0;
  };
  for (const m of source.matchAll(WORD)) {
    const between = source.slice(last, m.index).replace(/\p{N}[\p{N}\s().+-]*/gu, "#");
    last = m.index + m[0].length;
    if (known(m[0])) {
      flush();
      out += between + m[0];
    } else {
      if (!run) out += between;
      run++;
    }
  }
  flush();
  return out + source.slice(last).replace(/\p{N}[\p{N}\s().+-]*/gu, "#");
}

// В чатах слова интерфейса встречаются и в самой переписке: остаются только короткие подписи целиком из них
export function maskStrict(text: string): string {
  const words = text.match(WORD) ?? [];
  return words.length > 0 && words.length <= 6 && words.every(known) ? maskText(text) : maskAll(text);
}

// Служебное значение атрибута (data-qa, class, name): имена остаются, номера и хеши — нет
export function maskToken(value: string): string {
  if (!/^[\w\s:.,/[\]-]*$/.test(value)) return maskAll(value);
  return value
    .replace(/[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}/gi, "#")
    .replace(/[0-9a-f]{12,}/gi, "#")
    .replace(/\d{4,}/g, "#")
    .slice(0, 160);
}

// Чужой сайт — может быть портфолио или профиль человека: остаётся только то, что адрес был.
// Адрес hh.ru: параметры — только имена (кроме номера вакансии), регион в поддомене говорит, где живёт человек
export function maskUrl(raw: string, base = "https://hh.ru/"): string {
  let url: URL;
  try {
    url = new URL(raw, base);
  } catch {
    return "‹адрес›";
  }
  if (!/^https?:$/.test(url.protocol)) return `${url.protocol}‹…›`;
  if (!/(?:^|\.)hh\.ru$/.test(url.hostname)) return `${url.protocol}//другой-сайт/`;
  const host = /^(?!www\.|chatik\.|api\.|i\.)[^.]+\.hh\.ru$/.test(url.hostname) ? "регион.hh.ru" : url.hostname;
  const path = url.pathname.split("/").map((part, i, all) =>
    !part || /^[a-z][a-z_-]{0,40}$/i.test(part) || (/^\d+$/.test(part) && all[i - 1] === "vacancy") ? part : "#").join("/");
  const params = Array.from(url.searchParams).map(([name, value]) =>
    `${maskToken(name)}=${name === "vacancyId" && /^\d+$/.test(value) ? value : "…"}`);
  return `${url.protocol}//${host}${path}${params.length ? `?${params.join("&")}` : ""}`;
}

// Строка нашего журнала: слова свои, чужое — в кавычках, в названиях резюме, в тексте анкеты и ошибок сервера.
// personal — строки, известные целиком: вакансия, компания, названия резюме со страницы
export function maskLog(line: string, personal: string[] = []): string {
  let text = line;
  for (const value of [...personal].sort((a, b) => b.length - a.length))
    if (value.trim().length > 2) text = text.split(value).join("‹…›");
  if (/^(?:Резюме|Не удалось выбрать резюме|Анкета: нет ответа|Отказ открыт)/.test(text)) return maskText(text);
  return text
    .replace(/https?:\/\/[^\s"»)]+/g, (url) => maskUrl(url))
    .replace(/[^\s@"«(]+@[^\s@"»)]+/g, "‹почта›")
    .replace(/\+?\d[\d\s()-]{8,}\d/g, "‹номер›")
    .replace(/[\w-]{24,}/g, "‹…›")
    .replace(/"([^"]*)"/g, (_, inner: string) => `"${maskText(inner)}"`)
    .replace(/«([^«»]*)»/g, (_, inner: string) => `«${maskText(inner)}»`);
}
