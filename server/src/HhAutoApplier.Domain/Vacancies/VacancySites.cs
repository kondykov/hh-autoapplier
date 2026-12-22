namespace HhAutoApplier.Domain.Vacancies;

// Сайт вакансий (#32). Hosts — куда может вести ссылка вакансии: сам хост и его поддомены; PageUrl — страница вакансии по её номеру на сайте
public sealed record VacancySite(string Key, string Title, string[] Hosts, string PageUrl)
{
    // Ссылка открывается в браузере пользователя: только https и только на этот сайт
    public bool Owns(Uri url) => url.Scheme == Uri.UriSchemeHttps
        && Hosts.Any(host => url.Host == host || url.Host.EndsWith("." + host, StringComparison.Ordinal));

    public string Page(string externalId) => string.Format(System.Globalization.CultureInfo.InvariantCulture, PageUrl, Uri.EscapeDataString(externalId));
}

// Известные сайты. Сбор с сайта включает его IVacancySource с тем же ключом: сайт без источника только опознаётся
public static class VacancySites
{
    public const string Hh = "hh";

    public const string Habr = "habr";

    public static IReadOnlyList<VacancySite> All { get; } =
    [
        new(Hh, "hh.ru", ["hh.ru"], "https://hh.ru/vacancy/{0}"),
        new(Habr, "Хабр Карьера", ["career.habr.com"], "https://career.habr.com/vacancies/{0}"),
    ];

    public static VacancySite? Find(string key) => All.FirstOrDefault(site => site.Key == key);

    public static VacancySite Get(string key) => Find(key) ?? throw new DomainException($"Неизвестный сайт вакансий «{key}»");

    // Id вакансии: у hh.ru — номер как есть (так он уже хранится в откликах, диалогах и журнале LLM), у остальных — с приставкой сайта.
    // Разделитель — дефис: по двоеточию Telegram-бот делит данные кнопок
    public static string VacancyId(string key, string externalId) => key == Hh ? externalId : $"{key}-{externalId}";
}
