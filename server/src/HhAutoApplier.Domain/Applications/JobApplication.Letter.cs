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

    // Новые значения заменяют прежний блок в письме. Закрыта только просьба, значение которой действительно попало в письмо
    private void AnswerLetterRequests(List<LetterRequest> requests, string? template, DateTimeOffset at)
    {
        var previous = LetterAnswers.Block(LetterRequests.Where(r => r.Closed));
        if (CoverLetter is null)
        {
            LetterRequests = requests;
            return;
        }

        var letter = LetterAnswers.Compose(LetterAnswers.Strip(CoverLetter, previous), LetterAnswers.Block(requests), template);
        if (letter.Length > MaxCoverLetterLength)
        {
            LetterRequests = requests.Select(r => r.WithClosed(false)).ToList();
            ReviewLetterRequests($"{LetterRequestsPrefix}: письмо с ответами длиннее {MaxCoverLetterLength} знаков", at);
            return;
        }

        CoverLetter = letter;
        LetterRequests = requests.Select(r => r.WithClosed(r.CanClose)).ToList();
        if (LetterRequests.All(r => r.Closed))
            LetterRequestsState = LetterRequestsState.Closed;
        else
            ReviewLetterRequests(LetterRequestsReviewReason(true), at);
    }

    // Отклик уже на проверке остаётся со своей причиной: сомнение LLM видно человеку и после письма
    private void ReviewLetterRequests(string? reason, DateTimeOffset at)
    {
        if (Status == VacancyStatus.Queued)
            MoveTo(VacancyStatus.Review, reason, at);
    }

    // Почему отклик с просьбами идёт на проверку; null — может идти в очередь. Незакрываемые и сбой — всегда, как ошибки анкеты;
    // закрываемые сервером — как текстовые ответы анкет (#58): кроме поиска «без проверки» (reviewClosable = false)
    private string? LetterRequestsReviewReason(bool reviewClosable)
    {
        if (LetterRequestsState == LetterRequestsState.Failed)
            return LetterRequestsFailed;

        if (LetterRequestsState != LetterRequestsState.Found)
            return null;

        var problems = LetterRequests.Select(r => r.Problem).OfType<string>().Distinct().ToList();
        if (problems.Count > 0)
            return $"{LetterRequestsPrefix}: {string.Join("; ", problems)}";

        // Письмо человека после «Оценить заново»: сервер его не пишет, значит, и блок сам не появится
        if (reviewClosable || CoverLetter is not null)
            return $"{LetterRequestsPrefix}: проверить ответы";
        return null;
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
    }

    // Сбросить письмо, чтобы LLM написала его заново (поменялись резюме, шаблон или промпт)
    public void ResetCoverLetter()
    {
        if (Sent)
            throw new DomainException("Отклик уже отправлен — письмо не переписать");

        (CoverLetter, CoverLetterModel, CoverLetterAt) = (null, null, null);
        // Блок ушёл вместе с письмом: просьбы снова ждут закрытия. Закрытый без просьб — это одобренный человеком сбой извлечения
        if (LetterRequestsState is LetterRequestsState.Found or LetterRequestsState.Closed)
            (LetterRequests, LetterRequestsState) = (LetterRequests.Select(r => r.WithClosed(false)).ToList(),
                LetterRequests.Count == 0 ? LetterRequestsState.Failed : LetterRequestsState.Found);
    }

    // Письмо LLM не прошло проверку: без письма отклик не уходит сам, решает человек
    public void RequireLetterReview(string reason, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Queued or VacancyStatus.Review))
            throw new DomainException($"Письмо проверяется только для отклика в очереди или на проверке, сейчас {Status}");

        MoveTo(VacancyStatus.Review, $"{LetterReviewPrefix} — {reason}", at);
    }

    // На проверке из-за письма LLM, а не сомнительной оценки
    public bool LetterRejected => StatusReason?.StartsWith(LetterReviewPrefix, StringComparison.Ordinal) == true;

    // Модель письма, поправленного человеком на ручной проверке
    public const string ManualLetter = "manual";

    public const string LetterReviewPrefix = "письмо: проверить";

    private const string LetterRequestsPrefix = "просьбы к письму";

    private const string LetterRequestsFailed = $"{LetterRequestsPrefix}: не удалось разобрать, проверить вручную";

    // С запасом под лимит поля письма на hh.ru
    private const int MaxCoverLetterLength = 4000;
}
