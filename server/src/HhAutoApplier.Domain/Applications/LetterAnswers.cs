using System.Text.RegularExpressions;

namespace HhAutoApplier.Domain.Applications;

// Ответы на просьбы в письме (#72): модель письма их не видит, проверки #82 идут по письму без них.
// Собираются только из Answer: текст работодателя сюда не попадает. Чистые функции
public static class LetterAnswers
{
    // Подпись — последний абзац шаблона; длиннее — скорее обычный абзац
    private const int MaxSignature = 200;

    private const int MaxSignatureLines = 4;

    // Кодовое слово в начале, остальное — перед подписью шаблона, если письмо ей заканчивается: иначе подпись оказалась бы в середине
    public static string Compose(string letter, IReadOnlyCollection<LetterRequest> requests, string? template)
    {
        var body = letter.TrimEnd();
        if (Block(requests) is { Length: > 0 } block)
            body = Signature(template) is { } signature && body.EndsWith(signature, StringComparison.Ordinal) && body.Length > signature.Length
                ? $"{body[..^signature.Length].TrimEnd()}\n\n{block}\n\n{signature}"
                : $"{body}\n\n{block}";
        return $"{Opening(requests)}{body}";
    }

    // Прежние ответы при обновлении значений; человек их поправил — не найти, письмо остаётся как есть
    public static string Strip(string letter, IReadOnlyCollection<LetterRequest> requests)
    {
        if (Opening(requests) is { Length: > 0 } opening && letter.StartsWith(opening, StringComparison.Ordinal))
            letter = letter[opening.Length..];

        var block = Block(requests);
        var index = block == "" ? -1 : letter.LastIndexOf(block, StringComparison.Ordinal);
        if (index < 0)
            return letter;

        var before = letter[..index].TrimEnd();
        var after = letter[(index + block.Length)..].TrimStart();
        return after == "" ? before : $"{before}\n\n{after}";
    }

    private static string Opening(IEnumerable<LetterRequest> requests) =>
        requests.FirstOrDefault(r => r is { OpensLetter: true, Answer: not null }) is { } word ? $"{word.Answer}.\n\n" : "";

    // Короткие значения — одним абзацем без заголовка, ответы LLM — каждый своим
    private static string Block(IEnumerable<LetterRequest> requests)
    {
        var answered = requests.Where(r => r is { Answer: not null, OpensLetter: false }).ToList();
        var values = string.Join(" ", answered.Where(r => r.Type != LetterRequestType.Other).Select(Sentence).Distinct());
        return string.Join("\n\n", new[] { values }.Concat(answered.Where(r => r.Type == LetterRequestType.Other).Select(r => r.Answer!).Distinct()).Where(p => p != ""));
    }

    private static string Sentence(LetterRequest request) => request.Type switch
    {
        LetterRequestType.Arithmetic => $"Результат примера: {request.Value} = {request.Answer}.",
        LetterRequestType.Salary => $"Желаемая зарплата на руки: {request.Answer}.",
        LetterRequestType.CodeWord => $"Кодовое слово: {request.Answer}.",
        _ => $"{request.Answer}.",
    };

    private static string? Signature(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
            return null;

        var paragraphs = Regex.Split(template.Replace("\r\n", "\n").Trim(), @"\n[ \t]*\n", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        if (paragraphs.Length < 2)
            return null;

        var last = paragraphs[^1].Trim();
        return last.Length <= MaxSignature && last.Count(c => c == '\n') < MaxSignatureLines ? last : null;
    }
}
