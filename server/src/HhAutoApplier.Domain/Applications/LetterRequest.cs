using System.Text.RegularExpressions;
using HhAutoApplier.Domain.Candidates;
using HhAutoApplier.Domain.Services;

namespace HhAutoApplier.Domain.Applications;

// Что работодатель просит написать в письме (#72). Прочее — рассказ об опыте, ссылки, задания: ответ готовит LLM по фактам профиля,
// внешние действия сервер не выполняет
public enum LetterRequestType
{
    Arithmetic = 0,
    Salary = 1,
    TestTask = 2,
    CodeWord = 3,
    Other = 4,
}

// Состояние просьб отклика. NotExtracted — оценки ещё не было или отклик старый; None — просьб нет;
// Found — есть незакрытые; Closed — все закрыты письмом или решением человека; Failed — ответ модели не разобран, просьбы неизвестны
public enum LetterRequestsState
{
    NotExtracted = 0,
    None = 1,
    Found = 2,
    Closed = 3,
    Failed = 4,
}

// Просьба работодателя к письму; хранится в отклике JSON-ом. Text — цитата только для показа человеку: в письмо идёт лишь Answer.
// Answer появляется из проверенного источника (калькулятор, профиль кандидата, дословное кодовое слово) или от LLM для прочих просьб.
// Отклик с просьбами в очередь сам не уходит: письмо с ответами одобряет человек (решение владельца 2026-12-23)
public class LetterRequest
{
    public const int MaxText = 300;

    public const int MaxCodeWord = 30;

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(200);

    // «начинается со слова «Бэкап»»: модель часто относит это к прочим просьбам
    private static readonly Regex StartsWithWord = new(@"(?<!\p{L})нач(?:н|ин|ать)\p{L}*[^.!?\n]{0,40}?(?<!\p{L})сл[оа]в\p{L}*\s*:?\s*(?:[«""“„'](?<word>[^«»""“”„']{1,30})[»""”“'])?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, Timeout);

    public LetterRequestType Type { get; init; }

    public string Text { get; init; } = "";

    // Выражение в нормальной записи или кодовое слово; null — не прошло проверку или у типа значения нет
    public string? Value { get; init; }

    public string? Answer { get; init; }

    // Значение дописано в письмо или человек решил просьбу сам
    public bool Closed { get; init; }

    // Модель выделила значение из текста вакансии, но верим ему, только если оно дословно там есть и проходит проверку типа.
    // Значение модели для зарплаты и тестового не читается: они только из профиля кандидата
    public static LetterRequest Extracted(LetterRequestType type, string? text, string? value, string vacancyText)
    {
        var quote = Collapse(text ?? "");
        var source = Collapse(vacancyText);
        var candidate = Collapse(value ?? "");
        return type switch
        {
            LetterRequestType.Arithmetic when Occurs(source, candidate) && ArithmeticCalculator.Evaluate(candidate) is { } result =>
                new LetterRequest { Type = type, Text = Short(quote), Value = result.Expression, Answer = result.Value },
            LetterRequestType.CodeWord when Occurs(source, candidate) && IsCodeWord(candidate) =>
                new LetterRequest { Type = type, Text = Short(quote), Value = candidate, Answer = candidate },
            _ when StartWord(quote) is { } word && Occurs(source, word) && IsCodeWord(word) =>
                new LetterRequest { Type = LetterRequestType.CodeWord, Text = Short(quote), Value = word, Answer = word },
            // Фраза вместо слова («Дочитал до конца») — прочая просьба: в письмо её вписывает модель, проверяет человек
            LetterRequestType.CodeWord when quote != "" => new LetterRequest { Type = LetterRequestType.Other, Text = Short(quote) },
            _ => new LetterRequest { Type = type, Text = Short(quote) },
        };
    }

    // Список просьб без вводных фраз («В отклике пришлите:»), за которыми сразу идёт следующая просьба, и с распознанными кодовыми словами.
    // Нужен и для просьб, извлечённых раньше
    public static List<LetterRequest> Normalized(IEnumerable<LetterRequest> requests, string vacancyText)
    {
        var source = Collapse(vacancyText);
        var list = requests.Select(r => r is { Type: LetterRequestType.Other, Closed: false, Answer: null } ? Extracted(r.Type, r.Text, null, vacancyText) : r).ToList();
        return list.Where((r, i) => r.Closed || r.Type != LetterRequestType.Other || !r.Text.EndsWith(':')
            || !list.Skip(i + 1).Any(next => source.Contains($"{r.Text} {next.Text}", StringComparison.Ordinal) || source.Contains($"{r.Text} - {next.Text}", StringComparison.Ordinal))).ToList();
    }

    // Кодовое слово, с которого письмо должно начинаться
    public bool OpensLetter => Type == LetterRequestType.CodeWord && StartsWithWord.IsMatch(Text);

    private static string? StartWord(string quote) =>
        StartsWithWord.Match(quote) is { Success: true } m && m.Groups["word"].Success ? m.Groups["word"].Value.Trim() : null;

    public bool CanClose => Answer is not null;

    // Почему просьбу нельзя закрыть автоматически; null — можно
    public string? Problem => CanClose
        ? null
        : Type switch
        {
            LetterRequestType.Arithmetic => "пример не посчитан",
            LetterRequestType.Salary => "в профиле нет желаемой зарплаты",
            LetterRequestType.TestTask => "в профиле не указана готовность к тестовому",
            LetterRequestType.CodeWord when Value is null => "кодовое слово не прошло проверку",
            LetterRequestType.CodeWord => "кодовое слово ждёт подтверждения",
            _ => "прочая просьба — нет ответа из профиля, решает человек",
        };

    // Просьбы, извлечённые до 2026-12-23, ждут кнопки «Вставить слово»; новые слова вписываются сразу, письмо одобряет человек
    public LetterRequest ConfirmCodeWord()
    {
        if (Type != LetterRequestType.CodeWord || Value is null)
            throw new DomainException("Подтвердить можно только проверенное кодовое слово");

        return Copy(Value, Closed);
    }

    // Зарплата и готовность — только из профиля: при пустом профиле ответа нет, модель ничего не подставляет
    public LetterRequest WithProfile(CandidateProfile? profile) => Type switch
    {
        LetterRequestType.Salary => Copy(profile?.DesiredSalaryText, Closed),
        LetterRequestType.TestTask => Copy(profile?.TestTaskText, Closed),
        _ => this,
    };

    // Ответ LLM на прочую просьбу, прошедший проверки
    public LetterRequest WithAnswer(string answer) => Type == LetterRequestType.Other && !string.IsNullOrWhiteSpace(answer)
        ? Copy(answer.Trim(), Closed)
        : throw new DomainException("LLM отвечает только на прочие просьбы");

    // Письмо пишется заново: ответ LLM тоже
    public LetterRequest Reopened() => Copy(Type == LetterRequestType.Other ? null : Answer, false);

    public LetterRequest WithClosed(bool closed) => Copy(Answer, closed);

    private LetterRequest Copy(string? answer, bool closed) => new() { Type = Type, Text = Text, Value = Value, Answer = answer, Closed = closed };

    private static string Short(string text) => text.Length > MaxText ? text[..MaxText] : text;

    // Буквы и цифры, одно слово. Телефон цифрами — не кодовое слово, ссылка и почта не пройдут по символам
    private static bool IsCodeWord(string value) =>
        value.Length is > 0 and <= MaxCodeWord && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_')
        && char.IsLetterOrDigit(value[0]) && value.Any(char.IsLetter);

    // Дословно и не внутри другого слова или числа
    private static bool Occurs(string text, string value)
    {
        if (value == "")
            return false;

        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            var end = i + value.Length;
            if ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
        }

        return false;
    }

    private static string Collapse(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
