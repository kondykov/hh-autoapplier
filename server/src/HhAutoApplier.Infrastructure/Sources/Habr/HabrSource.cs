using System.Net;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.Sources.Habr;

public class HabrOptions
{
    public const string Section = "Habr";

    // Запросов нет, пока сайт не выбран хотя бы в одном поиске
    public bool Enabled { get; set; } = true;

    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36";
}

// Хабр Карьера без входа: открытая RSS-лента поиска (по 50 на страницу) и страницы вакансий. robots.txt то и другое разрешает.
// Для личного использования, с источником и ссылкой у каждой вакансии (решение владельца 2026-12-22, #32)
public class HabrSource : IVacancySource
{
    private readonly HttpClient _http;

    private readonly TimeProvider _clock;

    private readonly CollectorOptions _collector;

    public HabrSource(HttpClient http, IOptions<HabrOptions> options, IOptions<CollectorOptions> collector, TimeProvider clock)
    {
        _http = http;
        _clock = clock;
        _collector = collector.Value;
        _http.BaseAddress = new Uri("https://career.habr.com/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(options.Value.UserAgent);
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9");
    }

    public string Key => VacancySites.Habr;

    public string Name => VacancySites.Get(VacancySites.Habr).Title;

    // Лента не говорит, сколько всего нашлось, и листается до пустой страницы
    public int ResultLimit => int.MaxValue;

    public IReadOnlyList<SearchPart> Parts(SearchProfile search) => [];

    // Страница собирается по всем вариантам запроса. Регион и параметры поиска — от hh.ru, из них понятна только удалёнка
    public async Task<SearchPage> SearchAsync(SearchProfile search, int page, SearchPart? part, CancellationToken ct)
    {
        var found = new List<Vacancy>();
        var remote = RemoteOnly(search.ExtraParams) ? "&remote=true" : "";
        foreach (var (variant, i) in HabrQuery.Variants(search.Query).Select((variant, i) => (variant, i)))
        {
            // Между страницами пауза есть у сбора, между вариантами — своя
            if (i > 0)
                await Task.Delay(Random.Shared.Next(_collector.DelayMinMs, Math.Max(_collector.DelayMinMs, _collector.DelayMaxMs) + 1), ct);

            var (status, body) = await GetAsync($"vacancies/rss?q={Uri.EscapeDataString(variant)}&type=all&page={page + 1}{remote}", ct);
            if (status != HttpStatusCode.OK)
                throw Blocked($"ответ {(int)status} на поиск");

            var cards = HabrPageParser.ParseFeed(body, search.Name, _clock.GetUtcNow()) ?? throw Blocked("вместо ленты вакансий другая страница");
            found.AddRange(cards.Where(card => HabrQuery.Matches(card.Text, variant)).Select(card => card.Vacancy));
        }

        return new SearchPage(found.DistinctBy(v => v.Id).ToList(), null, []);
    }

    public async Task<VacancyPageState> LoadDetailsAsync(Vacancy vacancy, CancellationToken ct)
    {
        var (status, body) = await GetAsync($"vacancies/{vacancy.ExternalId}", ct);
        if (status == HttpStatusCode.NotFound)
            return VacancyPageState.Unavailable;
        if (status >= HttpStatusCode.InternalServerError)
            return VacancyPageState.TemporaryError;
        // Архивная вакансия — 410 с данными страницы
        if (status is not (HttpStatusCode.OK or HttpStatusCode.Gone))
            throw Blocked($"ответ {(int)status}");

        using var state = HabrPageParser.ExtractState(body);
        if (state is null || !HabrPageParser.ParseVacancy(state.RootElement, vacancy))
            return status == HttpStatusCode.Gone ? VacancyPageState.Archived : throw Blocked("на странице нет вакансии");

        return status == HttpStatusCode.Gone || HabrPageParser.IsArchived(state.RootElement) ? VacancyPageState.Archived : VacancyPageState.Available;
    }

    // Сеть и таймаут — остановка только этого сайта: сбор с остальных продолжается
    private async Task<(HttpStatusCode Status, string Body)> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException)
        {
            throw Blocked("сайт не отвечает");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw Blocked("сайт не ответил вовремя");
        }
    }

    // work_format=REMOTE — единственный формат в параметрах hh.ru
    private static bool RemoteOnly(string? extraParams)
    {
        var formats = (extraParams ?? "").Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.StartsWith("work_format=", StringComparison.OrdinalIgnoreCase) || p.StartsWith("schedule=", StringComparison.OrdinalIgnoreCase)).ToList();
        return formats.Count > 0 && formats.All(p => p.EndsWith("=REMOTE", StringComparison.OrdinalIgnoreCase));
    }

    private SourceBlockedException Blocked(string reason) => new(Name, reason);
}
