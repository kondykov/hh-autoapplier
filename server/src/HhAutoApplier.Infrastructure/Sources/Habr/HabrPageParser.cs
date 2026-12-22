using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Sources.Hh;

namespace HhAutoApplier.Infrastructure.Sources.Habr;

// Карточка из RSS-ленты; Text — название, описание ленты и навыки, по нему отбираются карточки запроса
public record HabrCard(Vacancy Vacancy, string Text);

// Разбор RSS-ленты поиска и страницы вакансии Хабр Карьеры (проверено вживую 2026-12-22).
// Единственное место, которое знает структуру страниц Хабра
public static partial class HabrPageParser
{
    private const string StateMarker = "data-ssr-state=\"true\">";

    // null — это не лента (капча, заглушка, другая разметка)
    public static IReadOnlyList<HabrCard>? ParseFeed(string xml, string searchName, DateTimeOffset now)
    {
        XDocument feed;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            feed = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        if (feed.Root?.Name.LocalName != "rss" || feed.Root.Element("channel") is not { } channel)
            return null;

        var cards = new List<HabrCard>();
        foreach (var item in channel.Elements("item"))
        {
            var link = Text(item, "link");
            if (VacancyPath().Match(link) is not { Success: true } match)
                continue;

            // «Требуется «Программист C#» (Томск)»: название — между первой и последней кавычкой
            var title = Text(item, "title");
            var name = Title().Match(title) is { Success: true } quoted ? quoted.Groups[1].Value : title;
            var vacancy = Vacancy.Create(VacancySites.VacancyId(VacancySites.Habr, match.Groups[1].Value), name, link, searchName, now, source: VacancySites.Habr);
            vacancy.UpdateCard(Text(item, "author"), null, null, null, null, Date(Text(item, "pubDate")));
            // Навыки в ленте слитно и с решёткой: «#ApacheKafka, #C#»
            cards.Add(new HabrCard(vacancy, $"{name} {Text(item, "description").Replace(" #", " ")}"));
        }

        return cards;
    }

    // Данные страницы: JSON в <script data-ssr-state>. null — их нет
    public static JsonDocument? ExtractState(string html)
    {
        var start = html.IndexOf(StateMarker, StringComparison.Ordinal);
        if (start < 0)
            return null;

        start += StateMarker.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        if (end < 0)
            return null;

        try
        {
            return JsonDocument.Parse(html[start..end]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // false — на странице нет этой вакансии. У архивной нет описания, навыков и зарплаты
    public static bool ParseVacancy(JsonElement state, Vacancy vacancy)
    {
        if (!TryVacancy(state, out var v) || !v.TryGetProperty("id", out var id) || id.ToString() != vacancy.ExternalId)
            return false;

        var company = v.TryGetProperty("company", out var c) ? Str(c, "title") : null;
        var salary = v.TryGetProperty("salary", out var s) && s.ValueKind == JsonValueKind.Object
            ? Salary.From(Int(s, "from"), Int(s, "to"), Str(s, "currency"))
            : null;
        // Гибрид Хабр отдельно не отмечает: без «можно удалённо» формат неизвестен, решает LLM по описанию
        var format = v.TryGetProperty("remoteWork", out var remote) && remote.ValueKind == JsonValueKind.True ? Vacancy.RemoteWorkFormat : null;
        var published = v.TryGetProperty("publishedDate", out var p) ? Date(Str(p, "date")) : null;
        vacancy.UpdateCard(company, string.Join(", ", Titles(v, "locations")), salary, format, false, published);

        var level = Str(v, "qualification");
        vacancy.UpdateDetails(Str(v, "title"), WithoutContacts(BlankLines().Replace(HhPageParser.HtmlToText(Str(v, "description")), "\n\n")), Titles(v, "skills"),
            level.StartsWith("Intern", StringComparison.OrdinalIgnoreCase) ? Vacancy.Internship : level);
        return true;
    }

    public static bool IsArchived(JsonElement state) =>
        TryVacancy(state, out var v) && v.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True;

    // Контакты рекрутеров не храним (решение владельца 2026-12-22, #32): отклик идёт через сайт, для оценки они не нужны.
    // Ник с @ — только рядом со словом о связи: @Transactional и @angular/core остаются
    public static string WithoutContacts(string text) =>
        Phone().Replace(Nick().Replace(Messenger().Replace(Email().Replace(text, Hidden), Hidden), m => m.Groups[1].Value + Hidden), Hidden);

    private const string Hidden = "[контакт скрыт]";

    private static bool TryVacancy(JsonElement state, out JsonElement vacancy)
    {
        vacancy = default;
        return state.ValueKind == JsonValueKind.Object && state.TryGetProperty("vacancy", out vacancy) && vacancy.ValueKind == JsonValueKind.Object;
    }

    private static List<string> Titles(JsonElement e, string name) =>
        e.TryGetProperty(name, out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Select(item => Str(item, "title")).Where(title => title != "").ToList()
            : [];

    private static string Text(XElement item, string name) => item.Element(name)?.Value.Trim() ?? "";

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : "";

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : null;

    // Npgsql пишет в timestamptz только UTC
    private static DateTimeOffset? Date(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date.ToUniversalTime() : null;

    [GeneratedRegex(@"^https://career\.habr\.com/vacancies/(\d{1,12})(?:[?#/]|$)")]
    private static partial Regex VacancyPath();

    // Разметка редактора Хабра — вложенные блоки: без этого между абзацами десяток пустых строк
    [GeneratedRegex(@"\s*\n\s*\n\s*")]
    private static partial Regex BlankLines();

    [GeneratedRegex("«(.+)»")]
    private static partial Regex Title();

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+")]
    private static partial Regex Email();

    [GeneratedRegex(@"(?:https?://)?(?:t\.me|telegram\.me|wa\.me|vk\.me)/[\w+/-]+(?:\?[^\s)]*)?", RegexOptions.IgnoreCase)]
    private static partial Regex Messenger();

    [GeneratedRegex(@"((?:telegram|телеграм|тг|tg|контакт|связ|пиш|писать|резюме)[^@\n]{0,40})@[A-Za-z]\w{3,31}", RegexOptions.IgnoreCase)]
    private static partial Regex Nick();

    [GeneratedRegex(@"(?<![\d.])(?:\+7|\+375|8)[\s(-]*\d{3}[\s)-]*\d{3}[\s-]*\d{2}[\s-]*\d{2}(?!\d)")]
    private static partial Regex Phone();
}
