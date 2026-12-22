using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Applications;

// Анкета работодателя: вопросы от расширения, ответы LLM и их проверка
public partial class JobApplication
{
    // Расширение встретило анкету: вопросы ждут ответов LLM, отклик уходит из очереди.
    // Анкета могла поменяться — прежние ответы сбрасываются.
    // Только из очереди (или повторно из анкеты): ответы LLM могут вести сразу в очередь, и анкета не должна вернуть туда
    // отклонённое вручную, ждущее проверки или ещё не оценённое
    public void RequireAnswers(IReadOnlyCollection<VacancyQuestion> questions, DateTimeOffset at)
    {
        if (Status is not (VacancyStatus.Queued or VacancyStatus.Questionnaire))
            throw new DomainException($"Анкета принимается только для отклика в очереди, сейчас {Status}");

        if (questions.Count == 0)
            throw new DomainException("В анкете нет вопросов");

        Questions = questions.ToList();
        MoveTo(VacancyStatus.Questionnaire, "анкета: ждёт ответов LLM", at);
    }

    // Ответы LLM в порядке вопросов. Неполные или с несуществующим вариантом — DomainException, отклик остаётся ждать.
    // Решение владельца (#58, пересмотр решения 2026-10-25): текстовые ответы LLM пишет сама и они уходят работодателю
    // от имени кандидата (в том числе свой текст к варианту, #202) — на ручную проверку (Review), кроме поиска «без проверки» (reviewText = false); ответы только
    // вариантами — сразу в очередь. problems — цифры не из фактов после повторной попытки: на проверку всегда.
    // remembered — номера вопросов (с 0) с ответами из сохранённых (#205); порядок проверки тот же: одобренный текст
    // видит человек, прежде чем он уйдёт другому работодателю
    public void AnswerQuestions(IReadOnlyList<IReadOnlyCollection<string>> answers, DateTimeOffset at, bool reviewText,
        IReadOnlyCollection<string>? problems = null, IReadOnlyCollection<int>? remembered = null)
    {
        if (Status != VacancyStatus.Questionnaire)
            throw new DomainException($"Ответы на анкету возможны только в статусе Questionnaire, сейчас {Status}");

        Questions = Answered(answers);
        foreach (var i in remembered ?? [])
            Questions[i].MarkRemembered();
        var source = Questions.All(q => q.Remembered == true) ? "сохранённые ответы" : "ответы LLM";
        if (problems is { Count: > 0 })
            MoveTo(VacancyStatus.Review, $"анкета: проверить — {string.Join("; ", problems)}", at);
        else if (reviewText && Questions.Any(q => q.Type == QuestionType.Text || q.HasOwnText))
            MoveTo(VacancyStatus.Review, $"анкета: проверить {source}", at);
        else
            MoveTo(VacancyStatus.Queued, $"анкета: {source}", at);
    }

    // LLM не ответила на все вопросы: решает человек. Одобрить — в очередь, расширение пришлёт анкету заново
    public void RequireQuestionnaireReview(string reason, DateTimeOffset at)
    {
        if (Status != VacancyStatus.Questionnaire)
            throw new DomainException($"Анкета уходит на проверку только из статуса Questionnaire, сейчас {Status}");

        MoveTo(VacancyStatus.Review, $"анкета: проверить — {reason}", at);
    }

    // Новый список вопросов с ответами; сначала проверяются все, чтобы при ошибке не остались ответы наполовину
    private List<VacancyQuestion> Answered(IReadOnlyList<IReadOnlyCollection<string>> answers)
    {
        if (answers.Count != Questions.Count)
            throw new DomainException($"Ответов {answers.Count}, а вопросов {Questions.Count}");

        var answered = Questions.Select(q => VacancyQuestion.Create(q.Text, q.Type, q.Options)).ToList();
        for (var i = 0; i < answered.Count; i++)
            answered[i].SetAnswer(answers[i]);
        return answered;
    }
}
