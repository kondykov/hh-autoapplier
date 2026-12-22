using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Dtos;

// Сохранённый ответ анкеты (#205). OwnOption — как в VacancyQuestionDto; Stale — срок вышел: не подставляется, пока не подтвердят
public record SavedAnswerDto(int Id, string Question, QuestionType Type, IReadOnlyList<string> Options, IReadOnlyList<string> Answer,
    string? OwnOption, DateTimeOffset ConfirmedAt, bool Stale)
{
    // Проекции в SQL нет: варианты и срок считает агрегат
    public static SavedAnswerDto From(SavedAnswer source, DateTimeOffset now)
    {
        var question = source.AsQuestion();
        return new SavedAnswerDto(source.Id, source.Question, source.Type, question.Choices, source.Answer, question.OwnOption,
            source.ConfirmedAt, source.IsStale(now));
    }
}
