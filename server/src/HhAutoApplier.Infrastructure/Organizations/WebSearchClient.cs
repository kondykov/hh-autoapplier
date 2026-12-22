using System.Text.Json;
using System.Text.RegularExpressions;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Llm;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Infrastructure.Organizations;

// Отзывы, новости и реквизиты компании через свой SearXNG (#189). Берутся только заголовки и отрывки выдачи: сами страницы не открываются.
// Поиск не настроен или не ответил — не сбой: досье собирается без него
public sealed partial class WebSearchClient(HttpClient http, OrganizationSearchOptions options, ILogger<WebSearchClient> logger)
{
    private const int MaxPerQuery = 4;

    private const int MaxText = 400;

    public bool IsConfigured => options.WebSearchUrl is not null;

    public async Task<IReadOnlyList<OrganizationPage>> SearchAsync(string company, string city, Func<CancellationToken, Task> pause, CancellationToken ct)
    {
        if (!IsConfigured)
            return [];

        var name = company.Replace("\"", " ").Trim();
        string[] queries = [$"\"{name}\" отзывы сотрудников о работодателе", $"\"{name}\" компания новости {city}".Trim(), $"\"{name}\" {city} ИНН ОГРН реквизиты"];
        var found = new List<OrganizationPage>();
        for (var i = 0; i < queries.Length; i++)
        {
            if (i > 0)
                await pause(ct);
            // Один сайт — один отрывок на запрос
            found.AddRange((await QueryAsync(queries[i], ct))
                .Where(p => Mentions(name, $"{p.Title} {p.Text}") && !IsSkipped(p.Url) && found.All(f => f.Url != p.Url))
                .DistinctBy(p => new Uri(p.Url).Host).Take(MaxPerQuery).ToList());
        }

        return found;
    }

    private async Task<IReadOnlyList<OrganizationPage>> QueryAsync(string query, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"{options.WebSearchUrl}/search?format=json&language=ru&q={Uri.EscapeDataString(query)}", ct);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            // Капча или отказ поисковика: [["yandex", "CAPTCHA"]] — иначе пустая выдача выглядела бы как «ничего не найдено»
            if (json.RootElement.TryGetProperty("unresponsive_engines", out var failed) && failed.ValueKind == JsonValueKind.Array && failed.GetArrayLength() > 0)
                logger.LogWarning("Поиск о компаниях: не ответили движки {Engines}", failed.GetRawText());
            return Read(json.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Поиск о компаниях не ответил — {Reason}", e.Message);
            return [];
        }
    }

    public static IReadOnlyList<OrganizationPage> Read(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return [];
        return results.EnumerateArray().Select(r => (Title: Str(r, "title"), Url: Str(r, "url"), Text: Str(r, "content"), Date: Str(r, "publishedDate")))
            .Where(r => r.Title != "" && r.Text != "" && Uri.TryCreate(r.Url, UriKind.Absolute, out var url) && url.Scheme is "https" or "http")
            .Select(r => new OrganizationPage($"{OrganizationDossier.SearchMark}: {r.Title}", r.Url,
                $"{(r.Date.Length >= 10 ? $"{r.Date[..10]}. " : "")}{(r.Text.Length > MaxText ? r.Text[..MaxText] : r.Text)}")).ToList();
    }

    // hh.ru уже прочитан карточкой; у Авито на страницах брендов даты и числа о профиле на площадке, модель принимает их за данные компании
    private static readonly string[] Skipped = [".hh.ru", ".avito.ru"];

    private static bool IsSkipped(string url) => Skipped.Any(s => $".{new Uri(url).Host}".EndsWith(s, StringComparison.Ordinal));

    // Отсев посторонней выдачи: в тексте есть хотя бы одно слово названия, кроме формы собственности
    public static bool Mentions(string company, string text)
    {
        var words = Words().Matches(company).Select(m => m.Value).Where(w => w.Length > 2 && !LegalForms.Contains(w)).ToList();
        return words.Count == 0 || words.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly HashSet<string> LegalForms = new(["ООО", "ОАО", "ЗАО", "ПАО", "НАО", "АНО", "Группа", "Компания", "Group", "LLC", "Ltd", "Inc"], StringComparer.OrdinalIgnoreCase);

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    [GeneratedRegex(@"[\p{L}\d]+")]
    private static partial Regex Words();
}
