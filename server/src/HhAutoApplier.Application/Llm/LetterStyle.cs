using System.Text.RegularExpressions;
using HhAutoApplier.Domain.Services;

namespace HhAutoApplier.Application.Llm;

// Чтобы текст работодателю не выглядел написанным нейросетью (решение владельца 2026-12-23): общие правила для промптов письма и ответов
// на просьбы и проверка кодом. Письма пишут недорогие модели: им нужны короткие правила с примерами, а запреты они обходят.
// Чистые функции — без LLM и БД
public static class LetterStyle
{
    // Причина в журнале LlmCalls и на проверке. Качество фактов она не оценивает: LlmQualityMonitor такие ответы не считает
    public const string Error = "похоже на шаблон";

    public const string Rules = """
        Как писать, чтобы было видно живого человека:
        1. Начинай сразу с дела: кто ты и что из твоего опыта подходит. Интерес к вакансии отдельной фразой не объявляй.
        2. Пиши разговорным деловым языком от первого лица: «делал», «настраивал», «разбирался». Полные предложения со связками («поэтому», «а ещё», «правда»), одни короче, другие длиннее.
        3. Возьми одно-два дела и расскажи, что именно сделал. Не перечисляй подряд больше трёх технологий.
        4. Без списков, нумерации, заголовков и ярлыков вроде «Опыт:». Соседние абзацы и предложения не строй по одной схеме.
        5. Не оценивай себя и не хвали компанию: без слов «успешно», «эффективно», «уверенно», «активно», «ваша команда». Без хвостов «что позволило…», «обеспечивая…».
        6. Не больше одного тире на текст.
        7. Закончил мысль — остановись. Без «буду рад обсудить», «готов ответить на вопросы», «жду ответа».
        Плохо: «Меня заинтересовала ваша вакансия. Имею успешный опыт ведения учёта, что позволило сократить сроки. Буду рад обсудить, чем могу быть полезен вашей команде.»
        Хорошо: «Последние два года вёл учёт на складе, в основном разбирался с расхождениями после инвентаризаций. У вас, судя по описанию, та же история, только точек больше, так что вникать долго не придётся.»
        Примеры — про другого человека: бери из них только тон, факты из них в текст не переноси.
        """;

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex Cliche = new(
        @"меня\s+(?:очень\s+)?(?:заинтересовал|привлекл)\p{L}*|(?:с\s+(?:большим\s+)?интересом|внимательно)\s+(?:ознакомил|изучил|прочитал)\p{L}*" +
        @"|(?:буду|был\p{L}*\s+бы)\s+рад\p{L}*|готов\p{L}*\s+(?:обсудить|ответить\s+на)|чем\s+(?:я\s+)?(?:могу|смогу)\s+быть\s+полез\p{L}*|(?:жду|надеюсь\s+на)\s+(?:ваш\p{L}*\s+)?(?:ответ|обратн)\p{L}*" +
        @"|ваш(?:ей|у|а)\s+команд\p{L}*|внести\s+(?:свой\s+)?вклад|богат\p{L}*\s+опыт\p{L}*|успешн\p{L}*|эффективн\p{L}*|активно\s+(?:заним|использ|примен|развива)\p{L}*|уверенн\p{L}*\s+(?:владе|работа|использ)\p{L}*" +
        @"|,\s*что\s+(?:позволил|позволяет|обеспечил|помогл)\p{L}*|,\s*(?:обеспечивая|позволяя|повышая|улучшая|ускоряя|сокращая)(?!\p{L})|не\s+только[^.!?\n]{1,80},\s*но\s+и|идеально\s+подхо\p{L}*|полностью\s+соответству\p{L}*",
        Options, Timeout);

    private static readonly Regex ListItem = new(@"^[ \t]*(?:[-–—•*]|\d{1,2}[.)])[ \t]+\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, Timeout);

    // «Опыт: …», «Взлом. Порты открыты» — короткий ярлык в начале абзаца
    private static readonly Regex Label = new(@"^[ \t]*\p{Lu}[\p{L} ]{2,30}(?::|\.(?=[ \t]+\p{Lu}))[ \t]*\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, Timeout);

    private static readonly Regex Dash = new(@"(?<=\s)[–—](?=\s)", Options, Timeout);

    private static readonly Regex SentenceBreak = new(@"(?<=[.!?…])\s+|\n+", Options, Timeout);

    private static readonly Regex Closing = new(@"^[ \t]*(?:с\s+уважением|telegram|тел)", Options | RegexOptions.Multiline, Timeout);

    private const int MaxTechnologies = 4;

    // Замечания к тексту — они же подсказки модели на повторе. Подпись с контактами не проверяется
    public static IReadOnlyList<string> Problems(string text, int maxLength)
    {
        var body = (Closing.Match(text) is { Success: true, Index: > 0 } signature ? text[..signature.Index] : text).Replace("\r\n", "\n").Trim();
        var problems = Cliche.Matches(body).Select(m => $"штамп «{m.Value.Trim(' ', ',')}»").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ListItem.IsMatch(body))
            problems.Add("список вместо обычного текста");
        if (Label.Matches(body).Count > 1)
            problems.Add("абзацы начинаются с ярлыков");
        if (Dash.Matches(body).Count is > 2 and var dashes)
            problems.Add($"тире в тексте: {dashes}, оставь одно");

        var sentences = SentenceBreak.Split(body).Where(s => s.Trim() != "").ToList();
        if (sentences.Any(s => StackExtractor.Find(s).Select(t => t.Name).Distinct().Count() > MaxTechnologies))
            problems.Add($"в одном предложении больше {MaxTechnologies} технологий подряд");
        var openings = sentences.Select(Opening).ToList();
        for (var i = 2; i < openings.Count; i++)
            if (openings[i] != "" && openings[i] == openings[i - 1] && openings[i] == openings[i - 2])
            {
                problems.Add($"три предложения подряд начинаются с «{openings[i]}»");
                break;
            }

        if (body.Length > maxLength)
            problems.Add($"длина {body.Length} знаков, нужно до {maxLength}");
        return problems;
    }

    private static string Opening(string sentence) =>
        sentence.Trim().Split(' ', 2)[0].Trim(',', '.', ':', '«', '»').ToLowerInvariant();
}
