using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Candidates;

// Агрегат: ответ, который человек одобрил на вопрос анкеты (#205). Тот же вопрос с теми же вариантами в анкете другой
// вакансии получает его без LLM
public class SavedAnswer
{
    public const int MaxAnswer = 2000;

    // Зарплата и дата выхода меняются быстрее остального
    public static readonly TimeSpan ChangingLifetime = TimeSpan.FromDays(30);

    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(180);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex Changing = new(
        @"зарплат|заработн|оклад|доход|компенсац|ожидани|\bзп\b|salary|когда|\bдат[аыуе]\b|срок|выйти|выход|приступить|notice",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    // Вопрос о самом работодателе («почему хотите к нам») или о тексте рядом («принимаете это условие»):
    // слова те же, а смысл в другой анкете другой
    private static readonly Regex Contextual = new(
        @"\b(это|этот|эта|эти|этого|этой|этому|этим|этом|эту|этих|данн(ый|ая|ое|ым|ого|ому|ой|ом|ую)|(выше|ниже)?указанн\w*|выше|ниже|следующ\w*"
        + @"|мы|нас|нам|нами|наш\w*|компани\w*|ваканси\w*|позици\w*|должност\w*|we|us|our|this|these|company|position|vacancy)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    // «ООО «Ромашка»» → «Ромашка»: в анкете компанию называют без формы собственности и кавычек
    private static readonly Regex LegalForm = new(@"^(ооо|ао|пао|зао|оао|ип|гк)\s+|[«»""'„“”]",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout);

    // Для EF
    private SavedAnswer()
    {
    }

    public int Id { get; private set; }

    public Guid UserId { get; private set; }

    // Отпечаток вопроса, его типа и вариантов: по нему ищется такой же вопрос
    public string Key { get; private set; } = "";

    public string Question { get; private set; } = "";

    public QuestionType Type { get; private set; }

    // Как в VacancyQuestion.Options, с пометкой пункта со своим текстом
    public List<string> Options { get; private set; } = [];

    public List<string> Answer { get; private set; } = [];

    // Когда человек последний раз одобрил или поправил ответ: от этой даты считается срок
    public DateTimeOffset ConfirmedAt { get; private set; }

    public static SavedAnswer Create(Guid userId, VacancyQuestion question, DateTimeOffset at) => new()
    {
        UserId = userId,
        Key = KeyOf(question),
        Question = question.Text,
        Type = question.Type,
        Options = [.. question.Options],
        Answer = [.. question.Answer],
        ConfirmedAt = at,
    };

    // Такой же вопрос одобрен снова: последнее решение человека важнее прежнего
    public void Confirm(VacancyQuestion question, DateTimeOffset at)
    {
        if (KeyOf(question) != Key)
            throw new DomainException("Это ответ на другой вопрос");

        (Answer, ConfirmedAt) = ([.. question.Answer], at);
    }

    // Правка в списке сохранённых; варианты проверяет вопрос
    public void Change(IReadOnlyCollection<string> answer, DateTimeOffset at)
    {
        if (answer.Sum(a => a.Length) > MaxAnswer)
            throw new DomainException($"Ответ длиннее {MaxAnswer} знаков");

        var question = AsQuestion();
        question.SetAnswer(answer);
        (Answer, ConfirmedAt) = ([.. question.Answer], at);
    }

    // Устаревший ответ не подставляется, пока человек не одобрит или не поправит его снова
    public bool IsStale(DateTimeOffset now) => now - ConfirmedAt > (Changing.IsMatch(Question) ? ChangingLifetime : Lifetime);

    public VacancyQuestion AsQuestion() => VacancyQuestion.Create(Question, Type, Options);

    // Регистр, порядок вариантов и знаки в конце вопроса не важны; остальное — точное совпадение
    public static string KeyOf(VacancyQuestion question) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new object[]
        {
            question.Type.ToString(),
            question.Text.ToLowerInvariant().TrimEnd(' ', '?', ':', '.', '!', '*'),
            question.Options.Select(o => o.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray(),
        })));

    // Вопросы анкеты, ответ на которые годится и другому работодателю, с номерами (с 0). Одинаковые вопросы одной анкеты
    // («Комментарий» дважды) различаются только местом — их не запоминаем
    public static IReadOnlyList<(int Index, VacancyQuestion Question)> Reusable(JobApplication application) =>
        application.Questions.Select((q, i) => (Index: i, Question: q))
            .Where(x => x.Question.Type != QuestionType.Unknown && !Contextual.IsMatch(x.Question.Text) && !Names(application.Vacancy, x.Question))
            .GroupBy(x => KeyOf(x.Question)).Where(g => g.Count() == 1).Select(g => g.Single()).ToList();

    // Название компании в вопросе или в ответе своими словами: другому работодателю такой ответ не годится
    private static bool Names(Vacancy vacancy, VacancyQuestion question)
    {
        var company = LegalForm.Replace(vacancy.Company.Trim(), "").Trim();
        return company.Length > 1 && question.Answer.Append(question.Text)
            .Any(t => Regex.IsMatch(t, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(company)}(?![\p{{L}}\p{{N}}])",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexTimeout));
    }
}
