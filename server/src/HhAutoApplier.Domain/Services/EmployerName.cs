using System.Text.RegularExpressions;

namespace HhAutoApplier.Domain.Services;

// Название работодателя. Номера компании источник не даёт, поэтому один и тот же работодатель узнаётся только по названию
public static partial class EmployerName
{
    // «ООО «Ромашка»» и «Ромашка, ООО» → «Ромашка»
    public static string WithoutForm(string company)
    {
        var name = Quotes().Replace(company, "").Trim();
        return FormAfter().Replace(FormBefore().Replace(name, ""), "").Trim();
    }

    // Ключ для сравнения: без формы собственности, кавычек, регистра и лишних пробелов, «ё» = «е».
    // Пусто — названия нет, сравнивать нечего
    public static string Key(string company) =>
        Spaces().Replace(WithoutForm(company), " ").ToLowerInvariant().Replace('ё', 'е');

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;

    [GeneratedRegex("[«»\"'„“”]", Options)]
    private static partial Regex Quotes();

    [GeneratedRegex(@"^(ооо|ао|пао|зао|оао|нко|ип|гк)\s+", Options)]
    private static partial Regex FormBefore();

    [GeneratedRegex(@"\s*,\s*(ооо|ао|пао|зао|оао|нко|ип|гк)$", Options)]
    private static partial Regex FormAfter();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
