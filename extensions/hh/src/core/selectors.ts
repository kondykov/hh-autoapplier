// Единственное место, где живут селекторы hh.ru
export const SELECTORS = {
  vacancyCard: '[data-qa="vacancy-serp__vacancy"]',
  vacancyTitle: '[data-qa="serp-item__title"]',
  companyName: '[data-qa="vacancy-serp__vacancy-employer"]',
  vacancyTitleLink: 'a[data-qa="serp-item__title"]',
  applyButton: '[data-qa="vacancy-serp__vacancy_response"]',
  respondedMarker: '[data-qa="vacancy-serp__vacancy_responded"]',

  responseModal: '[data-qa="vacancy-response-popup"]',
  responseModalTitle: '[data-qa="title"]',
  responseModalClose: '[data-qa="response-popup-close"]',
  coverLetterInput: '[data-qa="vacancy-response-popup-form-letter-input"]',
  addCoverLetterBtn: '[data-qa="add-cover-letter"]',
  coverLetterInputAlt:
    'form[id^="cover-letter-"] textarea[name="text"], [data-qa="textarea-native-wrapper"] textarea, textarea[name="text"]',
  submitButton:
    '[data-qa="vacancy-response-submit-popup"], [data-qa="vacancy-response-letter-submit"]',
  generateCoverLetterBtn: '[data-qa="generate-cover-letter"]',
  coverLetterToggle:
    '[data-qa="vacancy-response-letter-toggle"], [data-qa="vacancy-response-letter-toggle-text"]',


  employerAskingForTest: '[data-qa="employer-asking-for-test"]',
  taskQuestion: '[data-qa="task-question"]',
  testDescription: '[data-qa="test-description"]',
  taskBody: '[data-qa="task-body"]',
  // Вариант ответа анкеты: label с input radio/checkbox и текстом (проверено вживую 2026-10-25)
  taskOption: 'label[data-qa="cell"]',
  taskOptionText: '[data-qa="cell-text-content"]',
  // Пункт «Свой вариант» и поле его текста: поле есть в разметке всегда, но скрыто, пока пункт не выбран (#202; скрипты hh.ru 2026-12-22)
  taskOwnInput: 'input[type="radio"][value="open"], input[type="checkbox"][value="open"]',
  taskOwnField: 'textarea, input[type="text"]',
  radioInput: 'input[type="radio"]',
  checkboxInput: 'input[type="checkbox"]',
  vacancyResponseForm: "#RESPONSE_MODAL_FORM_ID",
  // Уведомления и ошибки страницы: где hh.ru может показать отказ по лимиту (#168)
  pageNotice: '[role="alert"], [role="status"], [aria-live], [data-qa*="notification"], [data-qa*="snackbar"], [data-qa*="error"]',
  // Текст не от hh.ru: вопросы и описание работодателя, вакансии рядом — признаки статуса в нём не ищутся
  foreignText:
    '[data-qa="vacancy-serp__vacancy"], [data-qa="vacancy-description"], [data-qa*="similar"], [data-qa*="related"], [data-qa="task-body"], [data-qa="test-description"]',

  alreadyRespondedText: '[data-qa="already-responded-text"]',
  // Блок «Резюме доставлено» после отклика без формы и письмо к нему вдогонку (#201; скрипты hh.ru 2026-12-22, вживую не снималось)
  deliveredMark: '[data-qa^="responded-success"]',
  lateLetterOpen: '[data-qa="responded-success-attach-cover-letter"], [data-qa="responded-success-attach-cover-letter-text"]',
  lateLetterInput: 'form[id^="cover-letter-"] textarea',
  lateLetterSubmit: '[data-qa="vacancy-response-letter-submit"]',
  lateLetterSent: '[data-qa="cover-letter-after-send"]',
  // Где «Вы откликнулись» говорит не о текущей вакансии: карточки (в том числе похожие), описание, блоки похожих (#110)
  notCurrentVacancy:
    '[data-qa="vacancy-serp__vacancy"], [data-qa="vacancy-description"], [data-qa*="similar"], [data-qa*="related"]',
  resumeTitle: '[data-qa="resume-title"]',
  // Список резюме на форме отклика: заголовок внутри кнопки, варианты — элементы listbox (проверено вживую 2026-10-24)
  resumeTrigger: '[role="button"]',
  resumeOption: '[role="option"]',
  // Поле и картинка капчи hh.ru (/account/captcha, проверено 2026-10-24)
  captcha: '[data-qa="account-captcha-input"], [data-qa="account-captcha-picture"]',
  // Окна страницы и капча стороннего сервиса в iframe (#203; окно «Пройдите капчу» — из скриптов hh.ru 2026-12-22)
  dialog: '[role="dialog"], [aria-modal="true"], dialog[open]',
  captchaFrame: 'iframe[src*="smartcaptcha"], iframe[src*="recaptcha"], iframe[src*="hcaptcha"]',
  captchaBadge: '.grecaptcha-badge, [src*="size=invisible"]',
  responseRejectWarning: '[data-qa="response-reject-warning"]',
  titleDescription: '[data-qa="title-description"]',

  responseCredsTitle: '[data-qa="vacancy-credentials"] [data-qa="cell-text-content"]',
  snippets: '[data-qa^="vacancy-serp__vacancy_snippet"]',
  cardFormatLabels: '[data-qa^="vacancy-label-work-schedule"], [data-qa*="work-format"]',
  pageSalary: '[data-qa="vacancy-salary"]',
  pageWorkFormat: '[data-qa="work-formats-text"], [data-qa="common-employment-text"]',
  pageSkills: '[data-qa="skills-element"]',
  pageDescription: '[data-qa="vacancy-description"]',
  // Данные страницы JSON-ом, в том числе status.archived (страница вакансии, проверено 2026-11-10)
  pageInitialState: "template#HH-Lux-InitialState",
  responseMainTitle: 'h1[data-qa="title"]',
  responseCompanyAvatar: '[aria-label][class*="magritte-avatar"]',
  taskTextarea: "textarea",
  // Чекбокс «только непрочитанные» (снято вживую 2026-12-22); прежнее имя — запасное
  chatUnreadFilter: '[data-qa="chatik-checkbox-only-unread"], [data-qa="chatik-filter-unread"]',

  vacancyApplyTop: '[data-qa="vacancy-response-link-top"]',
  vacancyApplyBottom: '[data-qa="vacancy-response-link-bottom"]',
  anyResponseButton: 'button[data-qa*="response"]',

  chatUnreadBadge: '[data-qa="chatik-info-badges"]',
  // Ссылка на чат в списке: a[data-qa="chatik-open-chat-N"] вокруг значка (снято вживую 2026-12-22); нет её — чат определяется по тексту значка
  chatLink: 'a[href*="/chat/"]',
  // Открытый чат: поле сообщения и предупреждение «переписка недоступна» (проверено вживую 2026-10-26)
  chatInput: '[data-qa="chatik-message-input"] textarea[data-qa="text-input"]',
  // Кнопка появляется только с текстом в поле: data-qa — из скрипта hh.ru (2026-12-22), на экране не снималась; без неё сообщение
  // уходит по Enter. record-complete («Отправить запись») — голосовое сообщение, не она
  chatSend: '[data-qa="chatik-do-send-message"], [data-qa="chatik-message-input"] button[data-qa*="send"]',
  chatWarning: '[data-qa="chatik-chat-warning"]',
} as const;

export const TEXT_MARKERS = {
  coverLetterRequired: "Сопроводительное письмо обязательное",
  alreadyResponded: "Вы откликнулись",
  delivered: "Резюме доставлено",
  captcha: /пройдите капчу|подтверд(?:ить|ите), что вы не робот/i,
} as const;

// Дневной лимит откликов hh.ru (#96): ошибка negotiations-limit-exceeded. Разметка и текст — из скрипта и данных
// страницы отклика (2026-12-22), сам отказ вживую не встречался; фикстура — HH_LIMIT_BLOCK. По тексту hh.ru лимит — 200 за 24 часа
export const HH_LIMIT = {
  selector: '[data-qa*="negotiations-limit"], [data-qa-popup-error-code="negotiations-limit-exceeded"], [data-qa*="limit-exceeded"]',
  text: /исчерпали (?:дневной |суточный )?лимит откликов|лимит откликов (?:на сегодня |в сутки )?(?:исчерпан|превышен)|не более \d+ откликов|negotiations-limit-exceeded/i,
} as const;
