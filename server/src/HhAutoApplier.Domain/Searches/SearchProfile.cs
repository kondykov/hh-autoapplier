using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Domain.Searches;

// Агрегат: сохранённый поиск — что искать у источников и как отбирать найденное
public class SearchProfile
{
    // Для EF
    private SearchProfile()
    {
    }

    public int Id { get; private set; }

    // Владелец поиска; null — владелец по умолчанию, пока нет пользователей (данные переходят первому администратору)
    public Guid? UserId { get; private set; }

    public string Name { get; private set; } = "";

    public string Query { get; private set; } = "";

    // Идентификатор региона hh.ru (например 89 — Тверь, 113 — Россия)
    public string? Area { get; private set; }

    // Дополнительные параметры страницы поиска hh.ru, например "work_format=REMOTE&experience=between1And3"
    public string? ExtraParams { get; private set; }

    // На каких сайтах искать (#32): ключи из VacancySites
    public string[] Sources { get; private set; } = [VacancySites.Hh];

    public bool Enabled { get; private set; } = true;

    public FilterRules Rules { get; private set; } = new();

    public static SearchProfile Create(string name, string query, string? area, string? extraParams, FilterRules? rules, bool enabled, Guid? userId = null,
        IEnumerable<string>? sources = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("У поиска нет имени");

        var search = new SearchProfile { Name = name.Trim(), UserId = userId };
        search.Update(query, area, extraParams, rules, enabled, sources);
        return search;
    }

    // sources = null — сайты не меняются: клиенты до #32 о них не знают
    public void Update(string query, string? area, string? extraParams, FilterRules? rules, bool enabled, IEnumerable<string>? sources = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            throw new DomainException("У поиска нет запроса");

        var sites = sources?.Select(s => VacancySites.Get(s.Trim().ToLowerInvariant()).Key).Distinct().ToArray();
        if (sites is { Length: 0 })
            throw new DomainException("У поиска не выбран ни один сайт");

        Query = query.Trim();
        Area = string.IsNullOrWhiteSpace(area) ? null : area.Trim();
        ExtraParams = string.IsNullOrWhiteSpace(extraParams) ? null : extraParams.Trim().TrimStart('&');
        Rules = rules ?? new FilterRules();
        Enabled = enabled;
        Sources = sites ?? Sources;
    }
}
