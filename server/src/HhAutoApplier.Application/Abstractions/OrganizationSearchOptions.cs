namespace HhAutoApplier.Application.Abstractions;

// Досье о компаниях (#189). ApiKey, BaseUrl и Model нужны только поиску Google (Gemini Developer API, инструмент google_search)
public class OrganizationSearchOptions
{
    public const string Section = "OrganizationSearch";

    // Своя обвязка: страница работодателя на hh.ru, сайт компании и вакансии, досье пишет модель задачи Organizations
    public const string Own = "own";

    public const string Google = "google";

    public const string GeminiHost = "generativelanguage.googleapis.com";

    public const string DefaultBaseUrl = $"https://{GeminiHost}/v1beta";

    public const string DefaultModel = "gemini-3.8-flash";

    public bool Enabled { get; set; } = true;

    public string Engine { get; set; } = Own;

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    // Пусто — ключ и модель уже настроенного подключения Gemini (Llm:Providers, Llm:Routes или основное), см. Resolve
    public string? ApiKey { get; set; }

    public string? Model { get; set; }

    // Адрес своего SearXNG для отзывов и новостей (режим own); пусто — досье без них
    public string? WebSearchUrl { get; set; }

    // На всё досье: чтение страниц и ответ модели
    public int TimeoutSeconds { get; set; } = 180;

    // Досье в сутки (UTC) на весь сервер; 0 — без ограничения. Одно досье — до двух страниц hh.ru или несколько платных запросов Google
    public int DailyRequestLimit { get; set; } = 20;

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(ApiKey);

    public bool UsesGoogle => Engine == Google;

    public OrganizationSearchOptions Resolve(LlmOptions llm)
    {
        var engine = string.IsNullOrWhiteSpace(Engine) ? Own : Engine.Trim().ToLowerInvariant();
        if (engine is not (Own or Google))
            throw new InvalidOperationException($"{Section}:Engine: неизвестное значение «{Engine}», допустимы {Own} и {Google}");

        var resolved = new OrganizationSearchOptions
        {
            Enabled = Enabled,
            Engine = engine,
            WebSearchUrl = string.IsNullOrWhiteSpace(WebSearchUrl) ? null : WebSearchUrl.Trim().TrimEnd('/'),
            BaseUrl = string.IsNullOrWhiteSpace(BaseUrl) ? DefaultBaseUrl : BaseUrl.Trim(),
            ApiKey = string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim(),
            Model = string.IsNullOrWhiteSpace(Model) ? null : Model.Trim(),
            TimeoutSeconds = TimeoutSeconds,
            DailyRequestLimit = DailyRequestLimit,
        };
        // Чужой ключ — только на адрес Google: при своём BaseUrl нужен и свой ключ
        if (resolved.ApiKey is null && IsGemini(resolved.BaseUrl))
        {
            var gemini = llm.Providers.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => p.Value)
                .Concat(llm.Routes.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase).Select(r => r.Value))
                .Where(o => o.IsSet).Select(o => o.Over(llm)).Append(llm)
                .FirstOrDefault(o => IsGemini(o.BaseUrl) && !string.IsNullOrWhiteSpace(o.ApiKey));
            resolved.ApiKey = gemini?.ApiKey;
            resolved.Model ??= gemini?.Model;
        }

        resolved.Model = (resolved.Model ?? DefaultModel).Replace("models/", "");
        return resolved;
    }

    private static bool IsGemini(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri is { Scheme: "https", Host: GeminiHost };
}
