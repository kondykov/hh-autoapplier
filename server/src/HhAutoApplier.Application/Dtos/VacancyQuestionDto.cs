using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Dtos;

// Вопрос анкеты работодателя; Answer пустой — ответа ещё нет.
// OwnOption — вариант из Options, к которому нужен свой текст (#202): ответ на него — «Свой вариант: текст».
// Remembered — ответ из сохранённых (#205): человек уже одобрял его на такой же вопрос
public record VacancyQuestionDto(string Question, QuestionType Type, IReadOnlyList<string> Options, IReadOnlyList<string> Answer, string? OwnOption = null,
    bool Remembered = false);
