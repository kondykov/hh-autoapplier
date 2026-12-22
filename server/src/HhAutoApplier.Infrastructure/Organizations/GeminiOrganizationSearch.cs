using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Organizations;
using HhAutoApplier.Infrastructure.Llm;

namespace HhAutoApplier.Infrastructure.Organizations;

// Родной API Gemini (models/{модель}:generateContent) с инструментом google_search (#189).
// Без повторов: поиск платный, повторить решает человек
public sealed class GeminiOrganizationSearch(HttpClient http, OrganizationSearchOptions options, LlmBudget budget) : IOrganizationSearch
{
    public const string ClientName = "organization-search";

    // В счёт входят и размышления модели
    private const int MaxOutputTokens = 16_384;

    public string Engine => OrganizationSearchOptions.Google;

    public bool IsConfigured => options.IsConfigured;

    public string Model => options.Model!;

    public int UsedToday => budget.Used;

    public int DailyLimit => options.DailyRequestLimit;

    public async Task<OrganizationSearchAnswer> SearchAsync(OrganizationQuestion question, CancellationToken ct)
    {
        var prompt = OrganizationResearch.Question(question.Name, question.Vacancies);
        if (!IsConfigured)
            throw new LlmUnavailableException("не задан ключ Gemini", notSent: true);
        if (!budget.TryTake(options.DailyRequestLimit))
            throw new LlmUnavailableException($"исчерпан дневной лимит досье о компаниях ({options.DailyRequestLimit})", notSent: true);

        // Ключ — в заголовке: адрес запроса попадает в логи HTTP-клиента
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{options.BaseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(Model)}:generateContent")
        {
            Content = JsonContent.Create(new
            {
                systemInstruction = new { parts = new[] { new { text = OrganizationResearch.Instruction } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
                tools = new[] { new { google_search = new { } } },
                generationConfig = new { maxOutputTokens = MaxOutputTokens },
            }),
        };
        request.Headers.Add("x-goog-api-key", options.ApiKey);

        try
        {
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (response.IsSuccessStatusCode)
                return Read(body, Model, prompt);

            budget.Return();
            throw new LlmUnavailableException(Failure(response.StatusCode, body));
        }
        catch (HttpRequestException e)
        {
            budget.Return();
            throw new LlmUnavailableException($"сеть: {e.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LlmUnavailableException($"нет ответа за {options.TimeoutSeconds} с");
        }
    }

    public static OrganizationSearchAnswer Read(string body, string model, string prompt)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var usage = Get(root, "usageMetadata");
            var candidate = Items(Get(root, "candidates")).FirstOrDefault();
            // thought — черновые размышления, не ответ
            var text = string.Concat(Items(Get(Get(candidate, "content"), "parts"))
                .Where(p => Get(p, "thought").ValueKind != JsonValueKind.True).Select(p => Str(p, "text")));
            var grounding = Get(candidate, "groundingMetadata");
            var sources = Items(Get(grounding, "groundingChunks")).Select(c => Get(c, "web"))
                .Select(w => (Title: Str(w, "title"), Url: Str(w, "uri")))
                .Where(s => Uri.TryCreate(s.Url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
                .Select(s => new OrganizationSource(s.Title == "" ? new Uri(s.Url).Host : s.Title, s.Url)).ToList();
            return new OrganizationSearchAnswer(text, sources, Str(Get(grounding, "searchEntryPoint"), "renderedContent"),
                OrganizationResearch.Problem(text, sources.Count, Str(candidate, "finishReason") == "STOP"), Str(root, "modelVersion") is { Length: > 0 } version ? version : model,
                Int(usage, "promptTokenCount"), Int(usage, "candidatesTokenCount") + Int(usage, "thoughtsTokenCount"),
                prompt, OrganizationResearch.Digest(text, sources.Count), OrganizationResearch.Connection);
        }
        catch (JsonException)
        {
            throw new LlmUnavailableException("ответ Gemini не разобран");
        }
    }

    private static string Failure(HttpStatusCode status, string body)
    {
        var message = "";
        try
        {
            using var json = JsonDocument.Parse(body);
            message = Str(Get(json.RootElement, "error"), "message");
        }
        catch (JsonException)
        {
            // Ответ не от API (прокси, шлюз): хватит кода
        }

        var hint = status is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden
            ? " Поиск Google не входит в бесплатный тариф: проверьте тариф и лимиты ключа." : "";
        return $"Gemini ответил {(int)status}: {(message.Length > 300 ? message[..300] : message)}{hint}";
    }

    private static JsonElement Get(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) ? value : default;

    private static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : [];

    private static string Str(JsonElement e, string name) => Get(e, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()! : "";

    private static int Int(JsonElement e, string name) => Get(e, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var n) ? n : 0;
}
