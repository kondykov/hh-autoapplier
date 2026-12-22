using System.Text.RegularExpressions;

namespace HhAutoApplier.Domain.Organizations;

// Агрегат: досье о компании (#189) — ответ модели по найденным страницам. Своё у каждого пользователя: по условиям Google ответ
// с его поиском показывается только тому, кто его запросил, без правок и вместе с подсказками поиска (SuggestionsHtml)
public partial class OrganizationProfile
{
    public const int MaxName = 300;

    public const int MaxSources = 40;

    // Предел условий Google на хранение текста ответа — два года
    public static readonly TimeSpan Retention = TimeSpan.FromDays(730);

    // Для EF
    private OrganizationProfile()
    {
    }

    public long Id { get; private set; }

    public Guid UserId { get; private set; }

    // Название для поиска записи: см. KeyOf
    public string Key { get; private set; } = "";

    public string Name { get; private set; } = "";

    // Текст ответа как есть; разделы — строками «## Заголовок»
    public string Text { get; private set; } = "";

    public List<OrganizationSource> Sources { get; private set; } = [];

    // HTML подсказок поиска от Google; у своей обвязки пусто: показывать рядом с ответом обязательно, только в изолированном фрейме
    public string SuggestionsHtml { get; private set; } = "";

    public string Model { get; private set; } = "";

    public DateTimeOffset ResearchedAt { get; private set; }

    // «Acme», « acme » и «ACME» — одна компания. Форму собственности не отбрасываем: «ООО Вектор» и «АО Вектор» — разные
    public static string KeyOf(string name) => Spaces().Replace(name.Trim(), " ").ToUpperInvariant();

    public static OrganizationProfile Create(Guid userId, string name)
    {
        var clean = Spaces().Replace(name.Trim(), " ");
        if (clean.Length is 0 or > MaxName)
            throw new DomainException($"Название компании — от 1 до {MaxName} символов");

        return new OrganizationProfile { UserId = userId, Key = KeyOf(clean), Name = clean };
    }

    // Новый ответ целиком заменяет прежний. Без источников — это не поиск, а память модели: такое досье не принимается
    public void Fill(string text, IEnumerable<OrganizationSource> sources, string suggestionsHtml, string model, DateTimeOffset at)
    {
        var found = sources.DistinctBy(s => s.Url).Take(MaxSources).ToList();
        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("Досье без текста");
        if (found.Count == 0)
            throw new DomainException("Досье без источников");

        (Text, Sources, SuggestionsHtml, Model, ResearchedAt) = (text.Trim(), found, suggestionsHtml, model, at);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

public class OrganizationSource
{
    // Для EF
    private OrganizationSource()
    {
    }

    public OrganizationSource(string title, string url) => (Title, Url) = (title, url);

    public string Title { get; private set; } = "";

    public string Url { get; private set; } = "";
}
