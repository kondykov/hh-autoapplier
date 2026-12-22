using System.Text.RegularExpressions;
using HhAutoApplier.Domain.Services;

namespace HhAutoApplier.Infrastructure.Sources.Habr;

// Запрос поиска пишется на языке hh.ru: NAME:(C# OR ".NET") NOT 1С. Хабр операторов не понимает и ищет нестрого
// (по «.NET» отдаёт и Python, и Java — 2026-12-22), поэтому запрос разбирается на варианты, каждый ищется отдельно,
// а карточки без слов запроса отбрасываются до загрузки страницы. Исключения (NOT) остаются правилам поиска
public static partial class HabrQuery
{
    public const int MaxVariants = 5;

    // Варианты запроса: все слова варианта обязательны
    public static IReadOnlyList<string> Variants(string query)
    {
        var text = Field().Replace(query, "");
        return Or().Split(text)
            .Select(part => Not().Split(part)[0])
            .Select(part => Spaces().Replace(And().Replace(Noise().Replace(part, " "), " "), " ").Trim())
            .Where(part => part != "").Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxVariants).ToList();
    }

    public static bool Matches(string text, string variant)
    {
        var normalized = TextNormalizer.Normalize(text);
        return variant.Split(' ').All(word => KeywordMatcher.Matches(normalized, word));
    }

    // NAME:, !DESCRIPTION: и прочие поля языка запросов hh.ru
    [GeneratedRegex(@"!?\b[A-Z_]{2,}:")]
    private static partial Regex Field();

    [GeneratedRegex(@"\s+OR\s+|\|")]
    private static partial Regex Or();

    [GeneratedRegex(@"(?:^|\s)NOT(?=\s|\()")]
    private static partial Regex Not();

    [GeneratedRegex(@"\bAND\b")]
    private static partial Regex And();

    [GeneratedRegex("[()\"«»!*]")]
    private static partial Regex Noise();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
