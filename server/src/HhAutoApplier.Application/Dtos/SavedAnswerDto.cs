using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Dtos;

// Сохранённый ответ анкеты (#205). OwnOption — как в VacancyQuestionDto; Stale — срок вышел: не подставляется, пока не подтвердят
public record SavedAnswerDto(int Id, string Question, QuestionType Type, IReadOnlyList<string> Options, IReadOnlyList<string> Answer,
    string? OwnOption, DateTimeOffset ConfirmedAt, bool Stale);
