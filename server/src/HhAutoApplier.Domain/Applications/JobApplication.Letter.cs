using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Applications;

// Сопроводительное письмо отклика и просьбы работодателя к нему (#72): извлечение, закрытие, проверка человеком
public partial class JobApplication
{
    // Итог извлечения — до вердикта и смены статуса, иначе расширение заберёт отклик раньше
    public void RecordLetterRequests(IReadOnlyCollection<LetterRequest> requests, CandidateProfile? profile)
    {
        if (Status != VacancyStatus.Pending)
            throw new DomainException($"Просьбы к письму извлекаются только при оценке, сейчас {Status}");

        LetterRequests = requests.Select(r => r.WithProfile(profile)).ToList();
        LetterRequestsState = LetterRequests.Count == 0 ? LetterRequestsState.None : LetterRequestsState.Found;
    }

    // Ответ модели не разобран: просьбы неизвестны, отклик пойдёт на проверку
    public void MarkLetterRequestsFailed()
    {
        if (Status != VacancyStatus.Pending)
            throw new DomainException($"Просьбы к письму извлекаются только при оценке, сейчас {Status}");

        (LetterRequests, LetterRequestsState) = ([], LetterRequestsState.Failed);
    }

    // После проверок письма (#82): сервер дописывает проверенные значения. Незакрытая просьба ведёт на проверку
    public void CloseLetterRequests(CandidateProfile? profile, string? template, DateTimeOffset at)
    {
        if (LetterRequestsState == LetterRequestsState.Failed && Status == VacancyStatus.Queued)
            MoveTo(VacancyStatus.Review, LetterRequestsFailed, at);

        if (LetterRequestsState == LetterRequestsState.Found)
            AnswerLetterRequests(LetterRequests.Select(r => r.WithProfile(profile)).ToList(), template, at);
    }

    // Человек на проверке: подтвердил кодовые слова и/или заполнил профиль. Статус не меняется — решение остаётся за «Одобрить»
    public void ResolveLetterRequests(IReadOnlyCollection<int> confirmCodeWords, CandidateProfile? profile, string? template, DateTimeOffset at)
    {
        if (Status != VacancyStatus.Review)
            throw new DomainException($"Просьбы к письму решаются только на проверке, сейчас {Status}");

        if (LetterRequestsState != LetterRequestsState.Found)
            throw new DomainException("Незакрытых просьб к письму нет");

        if (confirmCodeWords.Any(i => i < 0 || i >= LetterRequests.Count))
            throw new DomainException("Такой просьбы к письму нет");

        var requests = LetterRequests.Select((r, i) => (confirmCodeWords.Contains(i) ? r.ConfirmCodeWord() : r).WithProfile(profile)).ToList();
        AnswerLetterRequests(requests, template, at);
    }

    // Привести к нынешнему виду просьбы, извлечённые раньше: номера просьб для ответов LLM берутся после этого
    public void NormalizeLetterRequests()
    {
        if (LetterRequestsState == LetterRequestsState.Found)
            LetterRequests = LetterRequest.Normalized(LetterRequests, Vacancy.Description);
    }

    // Значение есть, а в письме его ещё нет: кодовое слово, распознанное в просьбе, извлечённой раньше
    public bool HasReadyAnswers => LetterRequests.Any(r => r.CanClose && !r.Closed);

    // Ответы LLM на прочие просьбы: номер в списке (с единицы) → текст. Отклик остаётся на проверке: письмо с ответами одобряет человек
    public void AnswerLetterRequests(IReadOnlyDictionary<int, string> answers, string? note, string? template, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Queued or VacancyStatus.Review) || LetterRequestsState != LetterRequestsState.Found || CoverLetter is null)
            throw new DomainException("Ответы на просьбы вписываются только в готовое письмо отклика с незакрытыми просьбами");

        AnswerLetterRequests(LetterRequests.Select((r, i) => answers.TryGetValue(i + 1, out var answer) ? r.WithAnswer(answer) : r).ToList(), template, at);
        if (note is not null)
            StatusReason = $"{StatusReason}; {note}";
    }

    // Новые значения заменяют прежний блок в письме. Закрыта только просьба, значение которой действительно попало в письмо
    private void AnswerLetterRequests(List<LetterRequest> requests, string? template, DateTimeOffset at)
    {
        var previous = LetterRequests.Where(r => r.Closed).ToList();
        if (CoverLetter is null)
        {
            LetterRequests = requests;
            return;
        }

        var letter = LetterAnswers.Compose(LetterAnswers.Strip(CoverLetter, previous), requests, template);
        if (letter.Length > MaxCoverLetterLength)
        {
            LetterRequests = requests.Select(r => r.WithClosed(false)).ToList();
            ReviewLetterRequests($"{LetterRequestsPrefix}: письмо с ответами длиннее {MaxCoverLetterLength} знаков", at);
            return;
        }

        CoverLetter = letter;
        LetterRequests = requests.Select(r => r.WithClosed(r.CanClose)).ToList();
        if (LetterRequests.All(r => r.Closed))
        {
            LetterRequestsState = LetterRequestsState.Closed;
            ReviewLetterRequests(LetterRequestsAnswered, at);
        }
        else
        {
            ReviewLetterRequests(LetterRequestsReviewReason(), at);
        }
    }

    // Отклик уже на проверке остаётся со своей причиной: сомнение LLM видно человеку и после письма. Обновляется только часть о просьбах
    private void ReviewLetterRequests(string? reason, DateTimeOffset at)
    {
        if (Status == VacancyStatus.Queued)
            MoveTo(VacancyStatus.Review, reason, at);
        else if (StatusReason?.IndexOf(LetterRequestsPrefix, StringComparison.Ordinal) is { } index and >= 0)
            StatusReason = StatusReason[..index] + reason;
    }

    // Почему отклик с просьбами идёт на проверку; null — может идти в очередь. Отклик с просьбами проверяет человек,
    // даже если у поиска стоит «без проверки» (решение владельца 2026-12-23)
    private string? LetterRequestsReviewReason()
    {
        if (LetterRequestsState == LetterRequestsState.Failed)
            return LetterRequestsFailed;

        if (LetterRequestsState != LetterRequestsState.Found)
            return null;

        var problems = LetterRequests.Select(r => r.Problem).OfType<string>().Distinct().ToList();
        if (problems.Count > 0)
            return $"{LetterRequestsPrefix}: {string.Join("; ", problems)}";

        return LetterRequestsAnswered;
    }

    // Письмо готовится до отклика: для отклика в очереди или на проверке
    public void SetCoverLetter(string text, string model, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Queued or VacancyStatus.Review))
            throw new DomainException($"Письмо готовится только для отклика в очереди или на проверке, сейчас {Status}");

        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("Пустое сопроводительное письмо");

        text = text.Trim();
        CoverLetter = text.Length > MaxCoverLetterLength ? text[..MaxCoverLetterLength] : text;
        (CoverLetterModel, CoverLetterAt) = (model, at);
        DropLetterNote();
    }

    // Замечание относилось к прежнему письму: новое проверено заново. Остальная причина остаётся, решает по-прежнему человек
    private void DropLetterNote()
    {
        if (Status != VacancyStatus.Review || StatusReason?.IndexOf(LetterReviewPrefix, StringComparison.Ordinal) is not { } start || start < 0)
            return;

        var requests = StatusReason.IndexOf(LetterRequestsPrefix, start, StringComparison.Ordinal);
        var rest = (StatusReason[..start] + (requests >= 0 ? StatusReason[requests..] : "")).TrimEnd(' ', ';');
        StatusReason = rest.Length > 0 ? rest : LetterRequestsReviewReason() ?? LetterRewritten;
    }

    // Сбросить письмо, чтобы LLM написала его заново (поменялись резюме, шаблон или промпт)
    public void ResetCoverLetter()
    {
        if (Sent)
            throw new DomainException("Отклик уже отправлен — письмо не переписать");

        (CoverLetter, CoverLetterModel, CoverLetterAt) = (null, null, null);
        // Блок ушёл вместе с письмом: просьбы снова ждут закрытия. Закрытый без просьб — это одобренный человеком сбой извлечения
        if (LetterRequestsState is LetterRequestsState.Found or LetterRequestsState.Closed)
            (LetterRequests, LetterRequestsState) = (LetterRequests.Select(r => r.Reopened()).ToList(),
                LetterRequests.Count == 0 ? LetterRequestsState.Failed : LetterRequestsState.Found);
    }

    // Письмо LLM не прошло проверку: без письма отклик не уходит сам, решает человек
    public void RequireLetterReview(string reason, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Queued or VacancyStatus.Review))
            throw new DomainException($"Письмо проверяется только для отклика в очереди или на проверке, сейчас {Status}");

        MoveTo(VacancyStatus.Review, $"{LetterReviewPrefix} — {reason}", at);
    }

    // Замечание к письму отклика, который уже на проверке по своей причине. Встаёт перед частью о просьбах: та обновляется отдельно
    public void NoteLetter(string note)
    {
        if (Status != VacancyStatus.Review)
            throw new DomainException($"Замечание к письму пишется только на проверке, сейчас {Status}");

        var text = $"{LetterReviewPrefix} — {note}";
        var index = StatusReason?.IndexOf(LetterRequestsPrefix, StringComparison.Ordinal) ?? -1;
        StatusReason = index >= 0 ? $"{StatusReason![..index]}{text}; {StatusReason[index..]}"
            : string.IsNullOrEmpty(StatusReason) ? text : $"{StatusReason}; {text}";
    }

    // На проверке из-за письма LLM, а не сомнительной оценки
    public bool LetterRejected => StatusReason?.StartsWith(LetterReviewPrefix, StringComparison.Ordinal) == true;

    // Модель письма, поправленного человеком на ручной проверке
    public const string ManualLetter = "manual";

    public const string LetterReviewPrefix = "письмо: проверить";

    private const string LetterRewritten = "письмо написано заново, посмотрите его";

    private const string LetterRequestsPrefix = "просьбы к письму";

    private const string LetterRequestsAnswered = $"{LetterRequestsPrefix}: проверить ответы";

    private const string LetterRequestsFailed = $"{LetterRequestsPrefix}: не удалось разобрать, проверить вручную";

    // С запасом под лимит поля письма на hh.ru
    private const int MaxCoverLetterLength = 4000;
}
