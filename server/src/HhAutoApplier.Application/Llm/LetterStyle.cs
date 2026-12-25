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
        Текст должен звучать так, будто человек сам написал его за пять минут:
        1. Говори о деле: где оно было, что было не так, что ты поменял. Одно дело с подробностью лучше пяти перечисленных: полный список есть в резюме.
        2. Простые слова от первого лица: «делал», «настраивал», «разбирался». Полные предложения, одни короче, другие длиннее. Между ними обычные связки: «поэтому», «а ещё», «правда».
        3. В предложении не больше трёх названий технологий.
        4. Без списков, нумерации, заголовков и ярлыков вроде «Опыт:». Соседние предложения не строй по одной схеме.
        5. Не оценивай себя и не хвали компанию. Нельзя: «успешно», «эффективно», «уверенно», «активно», «быстро включусь», «умею доводить до результата», «ваша команда».
        6. Не объясняй, что твой опыт доказывает: без хвостов «что позволило…», «что показывает…», «обеспечивая…», «поэтому готов…».
        7. Не больше одного тире на текст.
        8. Интерес к вакансии не объявляй. Закончил мысль — остановись: без «буду рад обсудить», «готов ответить на вопросы», «жду ответа».
        Плохо: «Я бухгалтер с более чем 5-летним опытом. Успешно вёл учёт, инвентаризацию, отчётность и сверки, что позволило сократить сроки на 30%. Готов быстро включиться в работу вашей команды.»
        Хорошо: «Последние два года веду учёт на складе. Больше всего времени уходило на расхождения после инвентаризаций: оказалось, что возвраты проводили задним числом, и я переделал порядок их приёмки. У вас, судя по описанию, та же история, только точек больше.»
        Примеры — про другого человека: бери из них только тон, факты из них в текст не переноси.
        """;

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    private static readonly Regex Cliche = new(
        @"меня\s+(?:очень\s+)?(?:заинтересовал|привлекл)\p{L}*|(?:с\s+(?:большим\s+)?интересом|внимательно)\s+(?:ознакомил|изучил|прочитал)\p{L}*" +
        @"|(?:готов\p{L}*|могу|смогу)\s+(?:быстро|сразу)(?!\p{L})|быстро\s+(?:включ|вольюсь|влиться)\p{L}*|(?:буду|был\p{L}*\s+бы)\s+рад\p{L}*|готов\p{L}*\s+(?:обсудить|ответить\s+на)|чем\s+(?:я\s+)?(?:могу|смогу)\s+быть\s+полез\p{L}*|(?:жду|надеюсь\s+на)\s+(?:ваш\p{L}*\s+)?(?:ответ|обратн)\p{L}*" +
        @"|ваш(?:ей|у|а)\s+команд\p{L}*|внести\s+(?:свой\s+)?вклад|богат\p{L}*\s+опыт\p{L}*|успешн\p{L}*|эффективн\p{L}*|активно\s+(?:заним|использ|примен|развива)\p{L}*|уверенн\p{L}*\s+(?:владе|работа|использ)\p{L}*" +
        @"|,\s*что\s+(?:позволил|позволяет|обеспечил|помогл|показывает|подтверждает|доказывает|говорит\s+о)\p{L}*|,\s*(?:обеспечивая|позволяя|повышая|улучшая|ускоряя|сокращая)(?!\p{L})|не\s+только[^.!?\n]{1,80},\s*но\s+и|идеально\s+подхо\p{L}*|полностью\s+соответству\p{L}*",
        Options, Timeout);

    private static readonly Regex ListItem = new(@"^[ \t]*(?:[-–—•*]|\d{1,2}[.)])[ \t]+\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, Timeout);

    // «Опыт: …», «Взлом. Порты открыты» — короткий ярлык в начале абзаца
    private static readonly Regex Label = new(@"^[ \t]*\p{Lu}[\p{L} ]{2,30}(?::|\.(?=[ \t]+\p{Lu}))[ \t]*\S", RegexOptions.CultureInvariant | RegexOptions.Multiline, Timeout);

    private static readonly Regex Dash = new(@"(?<=\s)[–—](?=\s)", Options, Timeout);

    private static readonly Regex SentenceBreak = new(@"(?<=[.!?…])\s+|\n+", Options, Timeout);

    private static readonly Regex Closing = new(@"^[ \t]*(?:с\s+уважением|telegram|тел)", Options | RegexOptions.Multiline, Timeout);

    // Хвост предложения без нового смысла: отрезается до точки. Деепричастие — только последним оборотом, иначе пропало бы сказуемое
    private static readonly Regex Tail = new(
        @",\s*(?:что\s+(?:позволил|позволяет|обеспечил|помогл|показывает|подтверждает|доказывает|говорит\s+о)\p{L}*[^.!?\n]*" +
        @"|котор\p{L}+\s+(?:позволя|помога|обеспечива)\p{L}*[^.!?\n]*" +
        @"|(?:обеспечивая|позволяя|повышая|улучшая|ускоряя|сокращая)(?!\p{L})[^,.!?\n]*" +
        @"|(?:так\s+что|поэтому|и)\s+(?:я\s+)?(?:готов\p{L}*|могу|смогу)\s+(?:быстро|сразу)(?!\p{L})[^.!?\n]*)(?=[.!?](?:\s|$))", Options, Timeout);

    // Предложение целиком из вежливых заготовок
    private static readonly Regex Filler = new(
        @"^(?:меня\s+(?:очень\s+)?(?:заинтересовал|привлекл)\p{L}*\s+(?:ваш\p{L}*\s+)?(?:ваканси\p{L}*|предложени\p{L}*)|(?:буду|был\p{L}*\s+бы)\s+рад\p{L}*|(?:поэтому\s+)?(?:я\s+)?(?:готов\p{L}*|могу|смогу)\s+(?:быстро|сразу|обсудить|ответить)(?!\p{L})|жду\s+(?:ваш\p{L}*\s+)?(?:ответ|обратн)\p{L}*)[^.!?\n]*[.!?]?$",
        Options, Timeout);

    // Оценка себя, без которой фраза остаётся целой
    private static readonly Regex Praise = new(@"(?<=\s)(?:успешно|эффективно)\s+(?=\p{Ll})", RegexOptions.CultureInvariant, Timeout);

    // Слова, которые держатся за предыдущее предложение: без него фраза теряет смысл
    private static readonly Regex Dependent = new(@"^(?:поэтому|при\s+этом|это|эт\p{L}{1,2}|так|там|тогда|потом|он\p{L}?|их|его|её)(?!\p{L})", Options, Timeout);

    private const int MaxTechnologies = 4;

    private const int MinSentences = 2;

    // Готовый текст правит код, а не ещё один запрос: недорогие модели повторяют заготовки и после замечания. Убираются только слова
    // без фактов, новых не добавляется. Подпись не трогается
    public static string Polish(string text)
    {
        var (body, signature) = Split(Plain(text));
        var paragraphs = Paragraphs(body).Select(p => string.Join(' ', Sentences(p).Select(s => Praise.Replace(Tail.Replace(s, ""), "")).Where(s => !Filler.IsMatch(s))))
            .Where(p => p != "").ToList();
        return paragraphs.Count == 0 ? text : Join(paragraphs, signature);
    }

    // Приветствие и подпись модель иногда теряет: сервер берёт их из шаблона сам. Нет их и в шаблоне — письмо без них
    public static string WithFrame(string letter, string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return letter;

        var (body, signature) = Split(letter.Replace("\r\n", "\n"));
        var (sample, closing) = Split(template.Replace("\r\n", "\n"));
        var first = Sentences(Paragraphs(body).FirstOrDefault() ?? "").FirstOrDefault() ?? "";
        var hello = Greeting.IsMatch(first) ? null : Sentences(Paragraphs(sample).FirstOrDefault() ?? "").FirstOrDefault(s => Greeting.IsMatch(s));
        return Join(hello is null ? [body] : [hello, body], signature == "" ? closing : signature);
    }

    // Письмо без предложений с этими отрывками. null — вырезать нельзя: отрывок не нашёлся, осталось слишком мало или порвалась связь
    public static string? Without(string text, IReadOnlyList<string> quotes, Func<string, string, bool> contains)
    {
        var (body, signature) = Split(text);
        var found = new HashSet<string>();
        var paragraphs = new List<string>();
        var (left, cut) = (0, false);
        foreach (var paragraph in Paragraphs(body))
        {
            var kept = new List<string>();
            foreach (var sentence in Sentences(paragraph))
            {
                var here = quotes.Where(q => contains(sentence, q)).ToList();
                if (here.Count > 0)
                {
                    found.UnionWith(here);
                    cut = true;
                    continue;
                }

                if (cut && Dependent.IsMatch(sentence))
                    return null;
                cut = false;
                kept.Add(sentence);
                left += Greeting.IsMatch(sentence) ? 0 : 1;
            }

            if (kept.Count > 0)
                paragraphs.Add(string.Join(' ', kept));
        }

        return left < MinSentences || quotes.Any(q => !found.Contains(q)) ? null : Join(paragraphs, signature);
    }

    private static readonly Regex Greeting = new(@"^(?:здравствуйте|добрый\s+(?:день|вечер)|доброе\s+утро|привет)[^.!?\n]{0,40}[.!,]?$", Options, Timeout);

    // Неразрывные дефисы и узкие пробелы с клавиатуры не набирают
    private static string Plain(string text) =>
        text.Replace("\r\n", "\n").Replace('\u2011', '-').Replace('\u00A0', ' ').Replace('\u202F', ' ').Replace('\u2009', ' ');

    private static (string Body, string Signature) Split(string text) =>
        Closing.Match(text) is { Success: true, Index: > 0 } signature ? (text[..signature.Index].Trim(), text[signature.Index..].Trim()) : (text.Trim(), "");

    // Модель ставит каждое предложение с новой строки: такие строки — один абзац, приветствие остаётся отдельно
    private static IEnumerable<string> Paragraphs(string body)
    {
        foreach (var block in Regex.Split(body, @"\n[ \t]*\n", RegexOptions.None, Timeout))
        {
            var lines = block.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
            if (lines.Count > 1 && Greeting.IsMatch(lines[0]))
            {
                yield return lines[0];
                lines.RemoveAt(0);
            }

            if (lines.Count > 0)
                yield return lines.Any(l => ListItem.IsMatch(l)) ? string.Join('\n', lines) : string.Join(' ', lines);
        }
    }

    private static List<string> Sentences(string paragraph) =>
        paragraph.Contains('\n') ? [paragraph] : SentenceBreak.Split(paragraph).Select(s => s.Trim()).Where(s => s != "").ToList();

    private static string Join(IEnumerable<string> paragraphs, string signature) =>
        string.Join("\n\n", signature == "" ? paragraphs : paragraphs.Append(signature));

    // Замечания к тексту — они же подсказки модели на повторе. Подпись с контактами не проверяется
    // Technical — разбор конфигурации или кода: нумерация, тире и названия подряд там обычны, проверяются только штампы и длина
    public static IReadOnlyList<string> Problems(string text, int maxLength, bool technical = false)
    {
        var body = Split(text.Replace("\r\n", "\n")).Body;
        var problems = Cliche.Matches(body).Select(m => $"штамп «{m.Value.Trim(' ', ',')}»").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (body.Length > maxLength)
            problems.Add($"длина {body.Length} знаков, нужно до {maxLength}");
        if (technical)
            return problems;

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

        return problems;
    }

    public static int SentenceCount(string text) => Paragraphs(Split(Plain(text)).Body).SelectMany(Sentences).Count(s => !Greeting.IsMatch(s));

    // Письмо, похожее на пересказ резюме: должность и стаж первой фразой, россыпь технологий и цифр
    public static IReadOnlyList<string> ResumeProblems(string text)
    {
        var body = Split(text.Replace("\r\n", "\n")).Body;
        var problems = new List<string>();
        if (Sentences(string.Join(' ', Paragraphs(body))).FirstOrDefault(s => !Greeting.IsMatch(s)) is { } first && Title.IsMatch(first))
            problems.Add("первая фраза — должность и стаж из резюме, начни с дела");
        if (StackExtractor.Find(body).Select(t => t.Name).Distinct().Count() is > MaxLetterTechnologies and var technologies)
            problems.Add($"технологий в письме {technologies}, оставь три-четыре главные");
        if (Metric.Matches(body).Count is > MaxLetterMetrics and var metrics)
            problems.Add($"цифр с результатами {metrics}, оставь одну или ни одной");
        return problems;
    }

    private const int MaxLetterTechnologies = 7;

    private const int MaxLetterMetrics = 2;

    private static readonly Regex Title = new(@"^я\s+[^!?\n]{0,40}(?:разработчик|инженер|программист|developer|engineer)", Options, Timeout);

    private static readonly Regex Metric = new(@"\d\s*(?:%|мс(?!\p{L})|сек|раз(?!\p{L}))", Options, Timeout);

    private static string Opening(string sentence) =>
        sentence.Trim().Split(' ', 2)[0].Trim(',', '.', ':', '«', '»').ToLowerInvariant();
}
