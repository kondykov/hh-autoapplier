namespace HhAutoApplier.Application.Abstractions;

// Поиск сведений о компаниях (#189): Gemini Developer API с инструментом google_search
public class OrganizationSearchOptions
{
    public const string Section = "OrganizationSearch";

    public const string GeminiHost = "generativelanguage.googleapis.com";

    public const string DefaultBaseUrl = $"https://{GeminiHost}/v1beta";

    public const string DefaultModel = "gemini-3.8-flash";

    public bool Enabled { get; set; } = true;

    public string BaseUrl { get; set; } = DefaultBaseUrl;

    // Пусто — ключ и модель уже настроенного подключения Gemini (Llm:Providers, Llm:Routes или основное), см. Resolve
    public string? ApiKey { get; set; }

    public string? Model { get; set; }

    // Поиск с размышлениями идёт дольше обычного ответа
    public int TimeoutSeconds { get; set; } = 180;

    // Досье в сутки (UTC) на весь сервер; 0 — без ограничения. Одно досье — несколько платных поисковых запросов
    public int DailyRequestLimit { get; set; } = 20;

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(ApiKey);

    public OrganizationSearchOptions Resolve(LlmOptions llm)
    {
        var resolved = new OrganizationSearchOptions
        {
            Enabled = Enabled,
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
