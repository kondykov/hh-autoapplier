using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Dtos;

// Карточка вакансии и отклик на неё одним объектом: поля и имена совпадают с прежним ответом API — клиенты не ломаются
public record VacancyDto
{
    public string? DuplicateOfVacancyId { get; init; }

    public IReadOnlyList<RegionalVacancyDto> OtherRegions { get; init; } = [];
    public required string Id { get; init; }

    // Сайт вакансии: hh, habr (#32)
    public required string Source { get; init; }

    public required string Title { get; init; }

    public required string Company { get; init; }

    public required string Url { get; init; }

    public required string Area { get; init; }

    public required string Description { get; init; }

    public int? SalaryFrom { get; init; }

    public int? SalaryTo { get; init; }

    public string? SalaryCurrency { get; init; }

    public required string WorkFormat { get; init; }

    public required string[] Stack { get; init; }

    // Требуемый опыт текстом (#72); новое поле — прежние клиенты его не читают
    public string? WorkExperience { get; init; }

    public bool HasTest { get; init; }

    public DateTimeOffset PublishedAt { get; init; }

    public DateTimeOffset CollectedAt { get; init; }

    // Когда вакансия встретилась в последний раз (#70); новые поля — прежние клиенты их не читают
    public DateTimeOffset LastSeenAt { get; init; }

    public bool VacancyArchived { get; init; }

    public required string SearchName { get; init; }

    public VacancyStatus Status { get; init; }

    public int Score { get; init; }

    public string? StatusReason { get; init; }

    public string? ResumeProfile { get; init; }

    public DateTimeOffset? AppliedAt { get; init; }

    // Число откликов на вакансию при сборе и перед своим откликом (#148); новые поля — прежние клиенты их не читают
    public int? ResponsesAtCollect { get; init; }

    public DateTimeOffset? ResponsesAtCollectAt { get; init; }

    public int? ResponsesAtApply { get; init; }

    // Последнее известное число откликов (#97): обновляется сбором
    public int? ResponsesNow { get; init; }

    public DateTimeOffset? ResponsesNowAt { get; init; }

    public LlmVerdict? LlmVerdict { get; init; }

    public int? LlmScore { get; init; }

    public string? LlmReason { get; init; }

    public string? LlmModel { get; init; }

    public DateTimeOffset? LlmEvaluatedAt { get; init; }

    public string? CoverLetter { get; init; }

    public string? CoverLetterModel { get; init; }

    public DateTimeOffset? CoverLetterAt { get; init; }

    public List<VacancyQuestionDto> Questions { get; init; } = [];

    // История статусов отклика (#8); новое поле — прежние клиенты его не читают
    public List<ApplicationEventDto> History { get; init; } = [];

    // Скрыта из списка (#71)
    public DateTimeOffset? HiddenAt { get; init; }

    // Отсеяна человеком, LLM или правилами: можно оценить заново и скрыть (#71)
    public bool Dismissed { get; init; }

    // Просьбы работодателя к письму (#72); новые поля — прежние клиенты их не читают
    public LetterRequestsState LetterRequestsState { get; init; }

    public List<LetterRequestDto> LetterRequests { get; init; } = [];

    // Прежние отказы этого работодателя по другим вакансиям (#91); null — не было. Новое поле — прежние клиенты его не читают
    public EmployerRejectionsDto? EmployerRejections { get; init; }

    // Отклик загружается вместе с вакансией и поиском (db.Applications). Проекции в SQL нет: архивность, отсев и опыт текстом считают агрегаты
    public static VacancyDto From(JobApplication source)
    {
        var vacancy = source.Vacancy;
        return new VacancyDto
        {
            Id = vacancy.Id,
            Source = vacancy.Source,
            DuplicateOfVacancyId = source.DuplicateOfVacancyId,
            Title = vacancy.Title,
            Company = vacancy.Company,
            Url = vacancy.Url,
            Area = vacancy.Area,
            Description = vacancy.Description,
            SalaryFrom = vacancy.SalaryFrom,
            SalaryTo = vacancy.SalaryTo,
            SalaryCurrency = vacancy.SalaryCurrency,
            WorkFormat = vacancy.WorkFormat,
            Stack = vacancy.Stack,
            WorkExperience = vacancy.WorkExperienceText,
            HasTest = vacancy.HasTest,
            PublishedAt = vacancy.PublishedAt,
            CollectedAt = vacancy.CollectedAt,
            LastSeenAt = vacancy.LastSeenAt,
            VacancyArchived = source.ClosedAsArchived,
            // Свой поиск, нашедший вакансию; удалён — пусто (имя чужого поиска из общей карточки не показываем)
            SearchName = source.Search?.Name ?? "",
            Status = source.Status,
            Score = source.Score,
            StatusReason = source.StatusReason,
            ResumeProfile = source.ResumeProfile,
            AppliedAt = source.AppliedAt,
            ResponsesAtCollect = vacancy.ResponsesAtCollect,
            ResponsesAtCollectAt = vacancy.ResponsesAtCollectAt,
            ResponsesAtApply = source.ResponsesAtApply,
            ResponsesNow = vacancy.ResponsesNow,
            ResponsesNowAt = vacancy.ResponsesNowAt,
            LlmVerdict = source.LlmVerdict,
            LlmScore = source.LlmScore,
            LlmReason = source.LlmReason,
            LlmModel = source.LlmModel,
            LlmEvaluatedAt = source.LlmEvaluatedAt,
            CoverLetter = source.CoverLetter,
            CoverLetterModel = source.CoverLetterModel,
            CoverLetterAt = source.CoverLetterAt,
            Questions = source.Questions.Select(q => new VacancyQuestionDto(q.Text, q.Type, q.Choices, q.Answer, q.OwnOption, q.Remembered == true)).ToList(),
            History = source.History.Select(e => new ApplicationEventDto(e.At, e.From, e.To, e.Reason)).ToList(),
            HiddenAt = source.HiddenAt,
            Dismissed = source.Dismissed,
            LetterRequestsState = source.LetterRequestsState,
            LetterRequests = source.LetterRequests.Select(r => new LetterRequestDto(r.Type, r.Text, r.Value, r.Answer, r.Closed, r.Problem)).ToList(),
        };
    }
}

public record RegionalVacancyDto(string Id, string Region, string Url);

// Text — цитата работодателя для показа; Value — выражение или кодовое слово; Answer — проверенное значение; Problem — почему не закрывается сама
public record LetterRequestDto(LetterRequestType Type, string Text, string? Value, string? Answer, bool Closed, string? Problem);
