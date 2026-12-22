using HhAutoApplier.Domain.Resumes;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Applications;

// Агрегат: отклик пользователя на вакансию — оценка, резюме, письмо, анкета и путь по статусам до отклика с историей.
// Вакансия общая (карточка с агрегатора), отклик — у каждого пользователя свой
public partial class JobApplication
{
    // Для EF
    private JobApplication()
    {
    }

    public int Id { get; private set; }

    public string VacancyId { get; private set; } = "";

    // Карточка вакансии — только для чтения: правила оценки и промпты LLM смотрят на неё
    public Vacancy Vacancy { get; private set; } = null!;

    // Владелец отклика — владелец поиска, который нашёл вакансию; null — владелец по умолчанию, пока нет пользователей
    public Guid? UserId { get; private set; }

    // Поиск владельца, нашедший вакансию: его правила — для оценки и анкеты. null — поиск удалён
    public int? SearchId { get; private set; }

    public SearchProfile? Search { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public VacancyStatus Status { get; private set; }

    public int Score { get; private set; }

    public string? StatusReason { get; private set; }

    public string? ResumeProfile { get; private set; }

    public DateTimeOffset? AppliedAt { get; private set; }

    public string? RegionalGroupKey { get; private set; }

    public string? DuplicateOfVacancyId { get; private set; }

    // Сколько откликов было на вакансию перед своим (#148): расширение читает со страницы вакансии перед «Отправить».
    // null — отправлено раньше #148, восстановлено по чату или число не прочиталось
    public int? ResponsesAtApply { get; private set; }

    public LlmVerdict? LlmVerdict { get; private set; }

    public int? LlmScore { get; private set; }

    public string? LlmReason { get; private set; }

    public string? LlmModel { get; private set; }

    public DateTimeOffset? LlmEvaluatedAt { get; private set; }

    // Сопроводительное письмо под вакансию от LLM; null — расширение берёт свой шаблон
    public string? CoverLetter { get; private set; }

    public string? CoverLetterModel { get; private set; }

    public DateTimeOffset? CoverLetterAt { get; private set; }

    // Анкета работодателя с ответами. Видна только со входом на hh.ru — её присылает расширение
    public List<VacancyQuestion> Questions { get; private set; } = [];

    // Переходы между статусами, по порядку
    public List<ApplicationEvent> History { get; private set; } = [];

    // Скрыт из списка: меняется только показ, статус и история остаются (#71). Скрытым может быть только отсеянный отклик
    public DateTimeOffset? HiddenAt { get; private set; }

    // Просьбы работодателя к письму (#72): извлекаются при LLM-оценке, закрываются проверенными значениями или человеком
    public LetterRequestsState LetterRequestsState { get; private set; }

    public List<LetterRequest> LetterRequests { get; private set; } = [];

    // Без закрывающего письма отклик не выдаётся расширению: при пустом письме оно возьмёт шаблон, и просьба останется без ответа.
    // Failed — просьбы неизвестны, это не «просьб нет»
    public bool AwaitsClosingLetter => LetterRequestsState is LetterRequestsState.Found or LetterRequestsState.Failed;

    public static JobApplication Create(Vacancy vacancy, Guid? userId, DateTimeOffset at, int? searchId = null) => new()
    {
        Vacancy = vacancy,
        VacancyId = vacancy.Id,
        UserId = userId,
        SearchId = searchId,
        CreatedAt = at,
        Status = VacancyStatus.New,
        History = [new ApplicationEvent { At = at, To = VacancyStatus.New }],
    };

    // Оценка правилами поиска. awaitLlm — прошедший правила отклик ждёт LLM-оценки (Pending), а не идёт сразу в очередь
    public void Evaluate(VacancyEvaluator evaluator, FilterRules rules, IEnumerable<ResumeProfile> resumes, DateTimeOffset at, bool awaitLlm = false)
    {
        EnsureNotRegionalDuplicate();
        if (Status is not (VacancyStatus.New or VacancyStatus.Queued or VacancyStatus.Skipped))
            throw new DomainException($"Отклик в статусе {Status} нельзя переоценить");

        var evaluation = evaluator.Evaluate(Vacancy, rules, resumes);
        (Score, ResumeProfile) = (evaluation.Score, evaluation.ResumeProfile);
        MoveTo(awaitLlm && evaluation.Status == VacancyStatus.Queued ? VacancyStatus.Pending : evaluation.Status, evaluation.Reason, at);
    }

    public void KeepAsRegionalOriginal(string groupKey) => RegionalGroupKey ??= groupKey;

    public void GroupRegionalDuplicate(JobApplication original, DateTimeOffset at)
    {
        if (Status != VacancyStatus.New || UserId != original.UserId || VacancyId == original.VacancyId || original.DuplicateOfVacancyId is not null)
            throw new DomainException("Нельзя объединить эти отклики");
        DuplicateOfVacancyId = original.VacancyId;
        MoveTo(VacancyStatus.Skipped, "региональный дубль", at);
    }

    // Повторная публикация вакансии, на которую отклик уже отправлен (#158): в очередь не идёт, «В очередь» вернёт вручную
    public void SkipRepost(string sentVacancyId, DateTimeOffset at)
    {
        EnsureNotRegionalDuplicate();
        if (Status is not (VacancyStatus.New or VacancyStatus.Pending or VacancyStatus.Review or VacancyStatus.Questionnaire or VacancyStatus.Queued))
            throw new DomainException($"Отклик в статусе {Status} не убрать как повторную публикацию");
        if (sentVacancyId == VacancyId)
            throw new DomainException("Повторная публикация — это другая вакансия");

        MoveTo(VacancyStatus.Skipped, $"{RepostReason} {sentVacancyId}", at);
    }

    // Та же вакансия есть на hh.ru и ждёт отклика там: его отправит расширение (#32). «В очередь» вернёт вручную
    public void SkipSameOnHh(string hhVacancyId, DateTimeOffset at)
    {
        EnsureNotRegionalDuplicate();
        CloseWaiting($"эта же вакансия есть на hh.ru: {hhVacancyId}", at);
    }

    // Пока отклик ждал, вакансия набрала больше откликов, чем разрешает правило поиска (#97). «В очередь» вернёт вручную
    public void SkipCrowded(string reason, DateTimeOffset at)
    {
        if (ConfirmedByUser)
            throw new DomainException("Отклик поставлен в очередь человеком: правило его не убирает");

        CloseWaiting(reason, at);
    }

    // Отклик одобрен на проверке или возвращён в очередь из отсева: решение человека важнее правил поиска
    public bool ConfirmedByUser => History.Any(e => e.Reason == ApprovedManually
        || (e.From is VacancyStatus.Skipped or VacancyStatus.Failed && e.To is VacancyStatus.Queued or VacancyStatus.Review));

    private const string ApprovedManually = "одобрено вручную";

    public const string RepostReason = "повторная публикация: отклик уже отправлен на вакансию";

    private void EnsureNotRegionalDuplicate()
    {
        if (DuplicateOfVacancyId is not null)
            throw new DomainException("Вакансия входит в группу региональных дублей");
    }

    // Страница вакансии недоступна, подтвердить импортную карточку нечем: отклик больше не ждёт (#59).
    // Только из New: уже оценённые, отправленные и решённые отклики не трогаем
    public void MarkVacancyUnavailable(DateTimeOffset at)
    {
        if (Status != VacancyStatus.New)
            throw new DomainException($"Отклик в статусе {Status} не ждёт подтверждения вакансии");

        MoveTo(VacancyStatus.Skipped, VacancyUnavailable, at);
    }

    // Вакансия ушла в архив, пока отклик ждал (#70): отправлять некуда, человек видит причину и может вернуть «В очередь»
    public void CloseVacancyArchived(DateTimeOffset at) => CloseWaiting(VacancyArchived, at);

    // Страницы вакансии больше нет: шире MarkVacancyUnavailable, закрывает и уже оценённые отклики (#70)
    public void CloseVacancyUnavailable(DateTimeOffset at) => CloseWaiting(VacancyUnavailable, at);

    // Откликнуться можно только на сайте работодателя (#94): формы hh.ru нет, в очереди отклик сломался бы
    public void CloseExternalResponse(DateTimeOffset at) => CloseWaiting(ExternalResponse, at);

    // Переоценка не состоялась: вакансия в архиве или её страницы нет (#147). Отклик остаётся отсеянным,
    // причина — по вакансии, а не прежняя (LLM или правила): оценивать его больше незачем
    // reason — VacancyArchived, VacancyUnavailable или ExternalResponse
    public void KeepDismissedVacancyGone(string reason, DateTimeOffset at)
    {
        if (!Dismissed)
            throw new DomainException($"Из статуса {Status} оценить заново нельзя");

        MoveTo(VacancyStatus.Skipped, reason, at);
    }

    // Только незавершённые: отправленные остаются как есть, а Skipped и Failed уже решены
    private void CloseWaiting(string reason, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.New or VacancyStatus.Pending or VacancyStatus.Review or VacancyStatus.Questionnaire or VacancyStatus.Queued))
            throw new DomainException($"Отклик в статусе {Status} не ждёт: закрыть по вакансии нельзя");

        MoveTo(VacancyStatus.Skipped, reason, at);
    }

    // Закрыт, потому что вакансия в архиве: и сбором, и расширением (оно шлёт ту же причину)
    public bool ClosedAsArchived => Status == VacancyStatus.Skipped && StatusReason == VacancyArchived;

    // Отсеян LLM (#127): вердикт Reject остаётся и после ручного возврата в очередь — так считаются возвращённые
    public bool RejectedByLlm => LlmVerdict == Vacancies.LlmVerdict.Reject;

    // Причина пропуска по вердикту LLM: её же ставит отмена возврата во вкладке «LLM → Отсев»
    public string? LlmRejectReason => RejectedByLlm ? $"LLM: {LlmReason}" : null;

    // LLM-оценка под резюме: подходящие — в очередь, сомнительные — на ручную проверку (Review; reviewDoubtful = false —
    // правило поиска «без проверки», сразу в очередь), неподходящие — пропуск с причиной.
    // resume — имя профиля, выбранное LLM; null — оставить выбор правил
    public void ApplyLlmEvaluation(LlmVerdict verdict, int score, string reason, string? resume, string model, DateTimeOffset at, bool reviewDoubtful)
    {
        if (Status != VacancyStatus.Pending)
            throw new DomainException($"LLM-оценка возможна только для отклика в статусе Pending, сейчас {Status}");

        (LlmVerdict, LlmScore, LlmReason, LlmModel, LlmEvaluatedAt) = (verdict, Math.Clamp(score, 0, 100), reason, model, at);
        Score = LlmScore.Value;
        if (!string.IsNullOrWhiteSpace(resume))
            ResumeProfile = resume;

        if (verdict == Vacancies.LlmVerdict.Reject)
        {
            MoveTo(VacancyStatus.Skipped, LlmRejectReason, at);
            return;
        }

        var doubtful = verdict == Vacancies.LlmVerdict.Doubtful;
        var requests = LetterRequestsReviewReason(reviewDoubtful);
        var why = string.Join("; ", new[] { doubtful ? $"LLM сомневается: {reason}" : null, requests }.Where(r => r is not null));
        MoveTo((doubtful && reviewDoubtful) || requests is not null ? VacancyStatus.Review : VacancyStatus.Queued, why == "" ? null : why, at);
    }

    // Ручная проверка: одобрить — в очередь; coverLetter — письмо, поправленное человеком (null — оставить письмо LLM);
    // answers — ответы анкеты, поправленные человеком, все по порядку вопросов (null — оставить ответы LLM)
    public void Approve(string? coverLetter, DateTimeOffset at, IReadOnlyList<IReadOnlyCollection<string>>? answers = null)
    {
        if (Status != VacancyStatus.Review)
            throw new DomainException($"Одобрить можно только отклик на проверке, сейчас {Status}");

        // Просьбы к письму закрывает решение человека, но письмо нужно: иначе расширение возьмёт шаблон
        if (AwaitsClosingLetter && string.IsNullOrWhiteSpace(coverLetter) && CoverLetter is null)
            throw new DomainException("Просьбы работодателя к письму не закрыты: напишите письмо");

        // Ответы — до письма: при ошибке в ответах письмо не меняется
        var answered = answers is null ? null : Answered(answers);
        if (!string.IsNullOrWhiteSpace(coverLetter))
            SetCoverLetter(coverLetter, ManualLetter, at);
        if (answered is not null)
            Questions = answered;
        if (AwaitsClosingLetter)
            (LetterRequests, LetterRequestsState) = (LetterRequests.Select(r => r.WithClosed(true)).ToList(), LetterRequestsState.Closed);
        MoveTo(VacancyStatus.Queued, ApprovedManually, at);
    }

    // Ручная проверка: отклонить — пропуск с причиной
    public void Decline(string? reason, DateTimeOffset at)
    {
        if (Status != VacancyStatus.Review)
            throw new DomainException($"Отклонить можно только отклик на проверке, сейчас {Status}");

        MoveTo(VacancyStatus.Skipped, string.IsNullOrWhiteSpace(reason) ? "отклонено вручную" : $"отклонено вручную: {reason.Trim()}", at);
    }

    // Отклик отправлен из очереди. Только из Queued и Questionnaire: не прошедший оценку или проверку отметить отправленным нельзя (#60)
    public void MarkApplied(string? resume, DateTimeOffset at, int? responses = null)
    {
        if (Sent)
            throw new DomainException("Отклик на вакансию уже отправлен");

        if (Status is not (VacancyStatus.Queued or VacancyStatus.Questionnaire))
            throw new DomainException($"Отправленным можно отметить только отклик в очереди или с анкетой, сейчас {Status}");

        AppliedAt = at;
        if (responses is >= 0)
            ResponsesAtApply = responses;
        if (!string.IsNullOrWhiteSpace(resume))
            ResumeProfile = resume;
        MoveTo(VacancyStatus.Applied, null, at);
    }

    // Чат на hh.ru есть, а статус потерялся: отклик уже у работодателя, поэтому из любого статуса до отправки (#26, #60)
    public void RecoverApplied(DateTimeOffset at)
    {
        if (Sent)
            throw new DomainException("Отклик на вакансию уже отправлен");

        AppliedAt = at;
        DuplicateOfVacancyId = null;
        MoveTo(VacancyStatus.Applied, "восстановлен по чату hh.ru", at);
    }

    public void Skip(string? reason, DateTimeOffset at)
    {
        if (Sent)
            throw new DomainException("Нельзя пропустить вакансию, на которую уже откликнулись");

        MoveTo(VacancyStatus.Skipped, reason ?? StatusReason, at);
    }

    public void Fail(string? reason, DateTimeOffset at)
    {
        if (Sent)
            throw new DomainException("Отклик уже отправлен — ошибка отклика невозможна");

        MoveTo(VacancyStatus.Failed, reason ?? StatusReason, at);
    }

    // Работодатель отказал после отклика, приглашения или собеседования
    public void Reject(string? reason, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Applied or VacancyStatus.Invited or VacancyStatus.Interview))
            throw new DomainException("Отказ возможен только после отклика");

        MoveTo(VacancyStatus.Rejected, reason ?? StatusReason, at);
    }

    // Работодатель пригласил (из чата hh.ru, #26)
    public void Invite(string? reason, DateTimeOffset at)
    {
        if (Status != VacancyStatus.Applied)
            throw new DomainException("Приглашение возможно только после отклика");

        MoveTo(VacancyStatus.Invited, reason, at);
    }

    // Работодатель назначил собеседование (из чата hh.ru, #122): после отклика или приглашения.
    // at раньше последнего перехода (пересчёт по старому сообщению) сдвигается к нему: история идёт по порядку
    public void ScheduleInterview(string? reason, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Applied or VacancyStatus.Invited))
            throw new DomainException($"Собеседование возможно только после отклика или приглашения, сейчас {Status}");

        var last = History.Count > 0 ? History[^1].At : at;
        MoveTo(VacancyStatus.Interview, reason, at < last ? last : at);
    }

    // Отклик уже у работодателя: письмо, анкету и статус до отклика не поменять
    public bool Sent => Status is VacancyStatus.Applied or VacancyStatus.Invited or VacancyStatus.Interview or VacancyStatus.Rejected;

    // Вернуть в очередь пропущенный или упавший отклик. С незакрытыми просьбами — на проверку: из очереди он бы не вышел
    public void Requeue(DateTimeOffset at)
    {
        EnsureNotRegionalDuplicate();
        if (Status is not (VacancyStatus.Skipped or VacancyStatus.Failed))
            throw new DomainException($"Из статуса {Status} в очередь вернуть нельзя");

        if (AwaitsClosingLetter)
            MoveTo(VacancyStatus.Review, LetterRequestsReviewReason(true), at);
        else
            MoveTo(VacancyStatus.Queued, null, at);
    }

    // Отсеян до отклика — человеком, LLM или правилами: такой отклик можно оценить заново и скрыть (#71).
    // Failed не входит: отклик «не подтверждён» мог уйти на hh.ru, для него есть «В очередь»
    public bool Dismissed => Status == VacancyStatus.Skipped && DuplicateOfVacancyId is null;

    // Оценить заново: письмо LLM и ответы анкеты привязаны к прежнему резюме и сбрасываются, письмо человека остаётся.
    // Импортная карточка ждёт в New, её подтвердит и оценит сбор; остальные — сразу правилами и затем в Pending на LLM.
    // Без настроенной LLM сценарий не запускается: это проверяет обработчик
    public void Reevaluate(VacancyEvaluator evaluator, FilterRules rules, IEnumerable<ResumeProfile> resumes, DateTimeOffset at)
    {
        EnsureNotRegionalDuplicate();
        if (!Dismissed)
            throw new DomainException($"Из статуса {Status} оценить заново нельзя");

        if (CoverLetterModel != ManualLetter)
            ResetCoverLetter();
        Questions = [];
        (LetterRequests, LetterRequestsState) = ([], LetterRequestsState.NotExtracted);
        (LlmVerdict, LlmScore, LlmReason, LlmModel, LlmEvaluatedAt) = (null, null, null, null, null);

        // Через New: правила могут снова отсеять, и без этого шага в истории не осталось бы записи
        MoveTo(VacancyStatus.New, Reevaluation, at);
        if (!Vacancy.Imported)
            Evaluate(evaluator, rules, resumes, at, awaitLlm: true);
    }

    // Повторное скрытие оставляет дату первого
    public void Hide(DateTimeOffset at)
    {
        if (!Dismissed)
            throw new DomainException($"Скрыть можно только отсеянный отклик, сейчас {Status}");

        HiddenAt ??= at;
    }

    public void Unhide() => HiddenAt = null;

    // Смена статуса с записью в историю; без смены статуса меняется только причина. Новый статус снимает скрытие:
    // иначе отклик в очереди или отправленный остался бы скрыт.
    // Список пересобирается, а не дополняется: так EF видит изменение JSON-колонки
    private void MoveTo(VacancyStatus status, string? reason, DateTimeOffset at)
    {
        if (status != Status)
        {
            History = [.. History, new ApplicationEvent { At = at, From = Status, To = status, Reason = reason }];
            HiddenAt = null;
        }

        (Status, StatusReason) = (status, reason);
    }

    // Правила поиска для оценки и анкеты; поиск удалён или не загружен — правила по умолчанию
    public FilterRules Rules => Search?.Rules ?? new FilterRules();

    // Причина пропуска, когда страница вакансии не открылась при подтверждении импортной карточки
    public const string VacancyUnavailable = "вакансия недоступна";

    // Причина пропуска архивной вакансии: такую же шлёт расширение (extensions/hh/src/queue/queue-mode.ts)
    public const string VacancyArchived = "вакансия в архиве";

    // Та же причина приходит от расширения (extensions/hh/src/queue/queue-mode.ts)
    public const string ExternalResponse = "отклик только на сайте работодателя";

    // Причина в истории, когда человек вернул отклик на оценку
    public const string Reevaluation = "повторная оценка";
}
