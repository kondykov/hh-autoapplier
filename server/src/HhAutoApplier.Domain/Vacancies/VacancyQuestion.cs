namespace HhAutoApplier.Domain.Vacancies;

// Тип вопроса анкеты работодателя: один вариант, несколько вариантов, свободный текст; Unknown — расширение не распознало поле
public enum QuestionType
{
    Radio = 0,
    Checkbox = 1,
    Text = 2,
    Unknown = 3,
}

// Вопрос анкеты работодателя и ответ на него; хранится в вакансии JSON-ом.
// Ответ: для Radio — один вариант, для Checkbox — один или несколько, для Text — одна строка; пусто — ответа нет.
// Ответ своим текстом на пункт «Свой вариант» (#202) — строка «Свой вариант: текст»
public class VacancyQuestion
{
    // Пункт со своим текстом хранится среди вариантов с этой пометкой: отдельное поле в jsonb потребовало бы миграции
    private const string OwnMark = ": …";

    public string Text { get; init; } = "";

    public QuestionType Type { get; init; }

    public List<string> Options { get; init; } = [];

    public List<string> Answer { get; private set; } = [];

    // Ответ взят из сохранённых (#205), а не от LLM: человек уже одобрял его в такой же анкете.
    // Не bool: в анкетах, записанных раньше, поля в JSON нет
    public bool? Remembered { get; private set; }

    // Пункт, к которому пишут свой текст («Свой вариант», «Другое»); null — такого нет
    public string? OwnOption => Options.FirstOrDefault(IsMarked) is { } own ? Unmark(own) : null;

    // Варианты так, как их видит человек: без служебной пометки
    public IReadOnlyList<string> Choices => Options.Select(o => IsMarked(o) ? Unmark(o) : o).ToList();

    // Своё в ответе: текст работодателю пишет LLM или человек, а не выбирает из готового
    public bool HasOwnText => Answer.Any(a => OwnText(a) is not null);

    // ownOption — подпись пункта со своим текстом, как на странице; двоеточие в конце подписи не учитывается
    public static VacancyQuestion Create(string text, QuestionType type, IEnumerable<string>? options, string? ownOption = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("У вопроса анкеты нет текста");

        var list = (options ?? []).Select(Collapse).Where(o => o != "").ToList();
        var own = Collapse(ownOption ?? "");
        if (own != "" && type is QuestionType.Radio or QuestionType.Checkbox)
        {
            var index = list.FindIndex(o => string.Equals(o, own, StringComparison.OrdinalIgnoreCase));
            var marked = own.TrimEnd(':', ' ') + OwnMark;
            if (index < 0)
                list.Add(marked);
            else
                list[index] = marked;
        }

        return new VacancyQuestion { Text = Collapse(text), Type = type, Options = list };
    }

    public static string OwnAnswer(string ownOption, string text) => $"{ownOption}: {Collapse(text)}";

    // Текст из ответа «Свой вариант: текст»; null — это обычный вариант или текста нет
    public string? OwnText(string value)
    {
        value = Collapse(value);
        if (OwnOption is not { } own || Choices.Contains(value, StringComparer.OrdinalIgnoreCase) || !value.StartsWith(own, StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = value[own.Length..].TrimStart();
        return rest.StartsWith(':') && rest.TrimStart(':', ' ') is { Length: > 0 } text ? text : null;
    }

    // Варианты сверяются без учёта регистра и лишних пробелов и сохраняются так, как написаны в анкете —
    // по этому тексту расширение найдёт их на странице
    public void SetAnswer(IReadOnlyCollection<string> answer)
    {
        var values = answer.Select(Collapse).Where(a => a != "").ToList();
        Answer = Type switch
        {
            QuestionType.Radio when values.Count == 1 => [MatchOption(values[0])],
            QuestionType.Checkbox when values.Count(v => OwnText(v) is not null) > 1 => throw new DomainException($"Свой текст в вопросе «{Text}» — только один"),
            QuestionType.Checkbox when values.Count > 0 => values.Select(MatchOption).Distinct().ToList(),
            QuestionType.Text when values.Count > 0 => [string.Join("\n", values)],
            QuestionType.Unknown => throw new DomainException($"Поле анкеты не распознано: «{Text}»"),
            _ => throw new DomainException($"Нет ответа на вопрос «{Text}»"),
        };
    }

    public void MarkRemembered() => Remembered = true;

    // Свой вариант без текста — не ответ: hh.ru такую анкету не примет, а работодатель увидел бы пустое поле
    private string MatchOption(string value)
    {
        if (OwnOption is { } own)
        {
            if (OwnText(value) is { } text)
                return OwnAnswer(own, text);
            if (string.Equals(value.TrimEnd(':', ' '), own, StringComparison.OrdinalIgnoreCase))
                throw new DomainException($"К варианту «{own}» в вопросе «{Text}» нужен свой текст");
        }

        return Options.FirstOrDefault(o => !IsMarked(o) && string.Equals(o, value, StringComparison.OrdinalIgnoreCase))
            ?? throw new DomainException($"Варианта «{value}» нет в вопросе «{Text}»");
    }

    private static bool IsMarked(string option) => option.EndsWith(OwnMark, StringComparison.Ordinal);

    private static string Unmark(string option) => option[..^OwnMark.Length];

    private static string Collapse(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
