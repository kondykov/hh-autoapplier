namespace HhAutoApplier.Application.Dtos;

public enum RejectionKind
{
    // Отказ по состоянию отклика на hh.ru
    Discard = 0,
    // Отказ только текстом в чате: распознала LLM, состояние отклика на hh.ru прежнее
    Chat = 1,
}

// Прежние отказы того же работодателя по другим вакансиям (#91). Items — последние, их может быть меньше Count
public record EmployerRejectionsDto(int Count, DateTimeOffset LastAt, IReadOnlyList<EmployerRejectionDto> Items);

// VacancyId и Url пусты, если чат был без вакансии; Resume — если отклика нет в базе
public record EmployerRejectionDto(string? VacancyId, string Title, string? Url, string? Resume, RejectionKind Kind, DateTimeOffset At);
