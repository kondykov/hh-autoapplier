using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Infrastructure.Sources.Hh;

// Разбор публичных страниц hh.ru: данные лежат JSON-ом в <template id="HH-Lux-InitialState">.
// Единственное место, которое знает структуру страниц hh.ru — при смене вёрстки правится только он
// Карточка работодателя для досье (#189): Text — её сведения строками
public sealed record HhEmployer(int Id, string Name, string Category, string SiteUrl, string Text)
{
    public string Url => $"https://hh.ru/employer/{Id}";

    // Частное лицо и частный рекрутер: о людях досье не собираются
    public bool IsPerson => IsPersonal(Category);

    public static bool IsPersonal(string category) => category.StartsWith("private", StringComparison.OrdinalIgnoreCase);
}

public static partial class HhPageParser
{
    private const string StateMarker = "id=\"HH-Lux-InitialState\"";

    private static readonly Dictionary<string, string> WorkFormats = new()
    {
        ["ON_SITE"] = "На месте работодателя",
        ["REMOTE"] = "Удалённо",
        ["HYBRID"] = "Гибрид",
        ["FIELD_WORK"] = "Разъездной",
    };

    public static JsonDocument? ExtractState(string html)
    {
        var tag = html.IndexOf(StateMarker, StringComparison.Ordinal);
        if (tag < 0) return null;
        var start = html.IndexOf('>', tag) + 1;
        var end = html.IndexOf("</", start, StringComparison.Ordinal);
        if (start <= 0 || end < 0) return null;
        try
        {
            return JsonDocument.Parse(WebUtility.HtmlDecode(html[start..end]));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // null — на странице нет выдачи (капча или другая вёрстка)
    public static IReadOnlyList<Vacancy>? ParseSearch(JsonElement state, string searchName, DateTimeOffset now)
    {
        if (!state.TryGetProperty("vacancySearchResult", out var result)
            || !result.TryGetProperty("vacancies", out var items) || items.ValueKind != JsonValueKind.Array)
            return null;

        // Ничего не найдено: hh.ru заполняет страницу посторонними вакансиями региона
        if (Int(result, "totalResults") == 0)
            return [];

        return items.EnumerateArray()
            .Where(i => i.TryGetProperty("vacancyId", out _))
            .Select(i =>
            {
                var id = CardId(i);
                var v = Vacancy.Create(id, Str(i, "name"), $"https://hh.ru/vacancy/{id}", searchName, now);
                var hasTest = i.TryGetProperty("userTestPresent", out var t) && t.ValueKind == JsonValueKind.True;
                UpdateCard(v, i, hasTest, Date(i, "publicationTime"));
                v.RecordResponses(Responses(i, "totalResponsesCount", "responsesCount"), now);
                return v;
            })
            .ToList();
    }

    // Карточки, которые уводят на страницу работодателя (#94). immediateRedirectUrl — единственный такой признак: по нему сам hh.ru вместо
    // формы отклика открывает адрес (скрипты и выдача 2026-12-22: Пятёрочка → hh.ru/article/…, Магнит → hh.ru/vrsurvey/…)
    public static IReadOnlyCollection<string> ExternalCards(JsonElement state) =>
        state.TryGetProperty("vacancySearchResult", out var result) && result.TryGetProperty("vacancies", out var items) && items.ValueKind == JsonValueKind.Array
            ? items.EnumerateArray().Where(i => i.TryGetProperty("vacancyId", out _) && Str(i, "immediateRedirectUrl") != "" && RedirectVacancyId(i) is null)
                .Select(CardId).ToHashSet()
            : [];

    // Страница работодателя вместо страницы вакансии: чужой сайт или лидогенерация на hh.ru. Вход, капча и прочее сюда не входят
    public static bool IsEmployerPage(Uri url) =>
        !(url.Host == "hh.ru" || url.Host.EndsWith(".hh.ru", StringComparison.Ordinal))
        || url.AbsolutePath.StartsWith("/article/", StringComparison.Ordinal) || url.AbsolutePath.StartsWith("/vrsurvey/", StringComparison.Ordinal);

    // Карточка может вести на другую вакансию hh.ru (Дикси, 2026-12-22: 35 из 50 карточек «Продавец»): откликаться надо на неё
    private static string CardId(JsonElement card) => RedirectVacancyId(card) ?? card.GetProperty("vacancyId").ToString();

    private static string? RedirectVacancyId(JsonElement card) => VacancyPath().Match(Str(card, "immediateRedirectUrl")) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"^https?://(?:[a-z0-9-]+\.)*hh\.ru/vacancy/(\d+)(?:[?#/]|$)")]
    private static partial Regex VacancyPath();

    // Сколько всего нашлось по запросу: больше 2000 hh.ru не пролистает (#161)
    public static int? TotalResults(JsonElement state) =>
        state.TryGetProperty("vacancySearchResult", out var result) ? Int(result, "totalResults") : null;

    // false — на странице нет вакансии
    public static bool ParseVacancy(JsonElement state, Vacancy vacancy, DateTimeOffset now)
    {
        if (!TryVacancy(state, out var v))
            return false;

        UpdateCard(vacancy, v, null, Date(v, "publicationTimeIso"));
        vacancy.RecordResponses(PageResponses(state), now);

        var skills = v.TryGetProperty("keySkills", out var ks) && ks.ValueKind == JsonValueKind.Array
            ? ks.EnumerateArray().Select(k => k.ValueKind == JsonValueKind.String ? k.GetString() ?? "" : Str(k, "name"))
                .Where(s => s != "").ToList()
            : [];
        var internship = v.TryGetProperty("internship", out var i) && i.ValueKind == JsonValueKind.True;
        vacancy.UpdateDetails(Str(v, "name"), HtmlToText(Str(v, "description")), skills, internship ? Vacancy.Internship : Str(v, "workExperience"));
        return true;
    }

    // Страница архивной вакансии отдаётся с кодом 200 и теми же данными, что и обычная. closedForApplicants у неё false,
    // признак — только status.archived (проверено вживую 2026-11-10)
    public static bool IsArchived(JsonElement state) =>
        TryVacancy(state, out var v)
        && v.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Object
        && status.TryGetProperty("archived", out var archived) && archived.ValueKind == JsonValueKind.True;

    // Число откликов на вакансию (#148). Текстом соискателю hh.ru его не показывает — только в данных страницы, точным числом
    // (проверено 2026-11-20 без входа): на странице vacancyFull.extraVacancyFields.{vacancyResponsesCount, totalResponsesCount},
    // в выдаче у карточки responsesCount и totalResponsesCount. Поля расходятся на единицы–десятки (разные кэши hh.ru),
    // а responsesCount в выдаче бывает устаревшим (14 при 176 на странице) — берётся большее. null — ни одного числа нет
    public static int? PageResponses(JsonElement state) =>
        state.TryGetProperty("vacancyView", out var view) && view.TryGetProperty("vacancyFull", out var full)
                                                         && full.TryGetProperty("extraVacancyFields", out var extra)
            ? Responses(extra, "vacancyResponsesCount", "totalResponsesCount")
            : null;

    private static int? Responses(JsonElement e, params string[] names) =>
        e.ValueKind == JsonValueKind.Object ? names.Select(n => Int(e, n)).Where(n => n >= 0).Max() : null;

    private static bool TryVacancy(JsonElement state, out JsonElement vacancy)
    {
        vacancy = default;
        return state.TryGetProperty("vacancyView", out var view)
               && view.TryGetProperty("vacancyFull", out var full)
               && full.TryGetProperty("vacancy", out vacancy);
    }

    // Работодатель вакансии (#189): номер и категория — со страницы вакансии. null — их там нет
    public static (int Id, string Category)? VacancyEmployer(JsonElement state) =>
        TryVacancy(state, out var v) && v.TryGetProperty("company", out var c) && c.ValueKind == JsonValueKind.Object && Int(c, "id") is { } id
            ? (id, Str(c, "category")) : null;

    // Страница работодателя hh.ru/employer/<номер>. null — на странице нет его данных
    public static HhEmployer? ParseEmployer(JsonElement state)
    {
        if (!state.TryGetProperty("employerInfo", out var e) || e.ValueKind != JsonValueKind.Object || Int(e, "id") is not { } id)
            return null;

        var lines = new List<string>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) lines.Add($"{label}: {value.Trim()}");
        }

        var site = e.TryGetProperty("site", out var s) ? Str(s, "href") : "";
        Add("Название", Str(e, "name"));
        Add("Город", Str(e, "address"));
        Add("Сайт", site);
        if (e.TryGetProperty("industries", out var industries) && industries.ValueKind == JsonValueKind.Array)
            Add("Отрасль", string.Join("; ", industries.EnumerateArray().Select(i => Str(i, "trl")).Where(t => t != "")));
        if (e.TryGetProperty("accreditedITEmployer", out var it) && it.ValueKind is JsonValueKind.True or JsonValueKind.False)
            Add("ИТ-аккредитация", it.ValueKind == JsonValueKind.True ? "есть" : "нет");
        if (state.TryGetProperty("employerOrganizationSchema", out var schema) && schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty("aggregateRating", out var rating) && rating.ValueKind == JsonValueKind.Object)
            Add("Оценка сотрудников на hh.ru", $"{rating.GetProperty("ratingValue")} из 5, отзывов: {rating.GetProperty("ratingCount")}");
        Add("Открытых вакансий", Int(state, "activeEmployerVacancyCount")?.ToString());
        Add("О себе", HtmlToText(Str(e, "description")));
        return new HhEmployer(id, Str(e, "name"), Str(e, "category"), site, string.Join("\n", lines));
    }

    // Поля, одинаковые в выдаче и на странице вакансии
    private static void UpdateCard(Vacancy vacancy, JsonElement v, bool? hasTest, DateTimeOffset? publishedAt)
    {
        var company = v.TryGetProperty("company", out var c) ? Str(c, "name") : null;
        var area = v.TryGetProperty("area", out var a) ? Str(a, "name") : null;
        var salary = v.TryGetProperty("compensation", out var comp) && comp.ValueKind == JsonValueKind.Object
            ? Salary.From(Int(comp, "from"), Int(comp, "to"), Str(comp, "currencyCode"))
            : null;
        var formats = string.Join(", ", WorkFormatCodes(v).Select(code => WorkFormats.GetValueOrDefault(code, code)).Distinct());

        vacancy.UpdateCard(company, area, salary, formats, hasTest, publishedAt);
    }

    // В выдаче: [{"workFormatsElement":["REMOTE"]}], на странице вакансии: ["REMOTE"]
    private static IEnumerable<string> WorkFormatCodes(JsonElement v)
    {
        if (!v.TryGetProperty("workFormats", out var wf) || wf.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in wf.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.String) yield return e.GetString()!;
            else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("workFormatsElement", out var inner)
                                                         && inner.ValueKind == JsonValueKind.Array)
                foreach (var c in inner.EnumerateArray())
                    if (c.ValueKind == JsonValueKind.String)
                        yield return c.GetString()!;
        }
    }

    public static string HtmlToText(string? html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var text = Tags().Replace(html.Replace("<li>", "\n- ").Replace("</p>", "\n").Replace("<br", "\n<br"), " ");
        return Spaces().Replace(WebUtility.HtmlDecode(text), " ").Trim();
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString() ?? ""
            : "";

    private static int? Int(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : null;

    // hh.ru отдаёт время с московским смещением, а Npgsql пишет в timestamptz только UTC
    private static DateTimeOffset? Date(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Str(e, name), out var d) ? d.ToUniversalTime() : null;

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();
}