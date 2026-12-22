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
}

public record RegionalVacancyDto(string Id, string Region, string Url);

// Text — цитата работодателя для показа; Value — выражение или кодовое слово; Answer — проверенное значение; Problem — почему не закрывается сама
public record LetterRequestDto(LetterRequestType Type, string Text, string? Value, string? Answer, bool Closed, string? Problem);
