using System.Net;
using System.Text.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.Sources.Hh;

public class HhOptions
{
    public const string Section = "Hh";

    public bool Enabled { get; set; } = true;

    // Обычный браузерный User-Agent: публичные страницы hh.ru отдаются без входа
    public string UserAgent { get; set; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/159.0.0.0 Safari/537.36";
}

// Источник hh.ru без токена и аккаунта: публичная выдача и страницы вакансий.
// hh.ru перенаправляет на региональный поддомен по IP — редиректы и cookie обрабатывает HttpClient
public class HhWebSource : IVacancySource
{
    private readonly HttpClient _http;

    private readonly TimeProvider _clock;

    private readonly CollectorOptions _collector;

    public HhWebSource(HttpClient http, IOptions<HhOptions> options, IOptions<CollectorOptions> collector, TimeProvider clock)
    {
        _http = http;
        _clock = clock;
        _collector = collector.Value;
        _http.BaseAddress = new Uri("https://hh.ru/");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(options.Value.UserAgent);
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9");
    }

    public string Key => VacancySites.Hh;

    public string Name => "hh.ru";

    // 40 страниц по 50 вакансий
    public int ResultLimit => 2000;

    // По требуемому опыту: он указан у каждой вакансии, и ровно один — части не пересекаются и вместе дают всю выдачу
    private static readonly SearchPart[] ByExperience =
    [
        new("без опыта", "experience=noExperience"),
        new("опыт 1–3 года", "experience=between1And3"),
        new("опыт 3–6 лет", "experience=between3And6"),
        new("опыт более 6 лет", "experience=moreThan6"),
    ];

    public IReadOnlyList<SearchPart> Parts(SearchProfile search) =>
        search.ExtraParams?.Contains("experience=", StringComparison.OrdinalIgnoreCase) == true ? [] : ByExperience;

    public async Task<SearchPage> SearchAsync(SearchProfile search, int page, SearchPart? part, CancellationToken ct)
    {
        var url = $"search/vacancy?text={Uri.EscapeDataString(search.Query)}&page={page}&order_by=publication_time";
        if (!string.IsNullOrWhiteSpace(search.Area)) url += $"&area={Uri.EscapeDataString(search.Area)}";
        if (!string.IsNullOrWhiteSpace(search.ExtraParams)) url += "&" + search.ExtraParams.TrimStart('&');

        if (part is not null) url += "&" + part.Params;

        using var state = await LoadSearchAsync(url, ct) ?? throw Blocked("на странице поиска нет данных");
        var vacancies = HhPageParser.ParseSearch(state.RootElement, search.Name, _clock.GetUtcNow()) ?? throw Blocked("на странице поиска нет выдачи");
        return new SearchPage(vacancies, HhPageParser.TotalResults(state.RootElement), HhPageParser.ExternalCards(state.RootElement));
    }

    // Ошибка сервера hh.ru останавливает только его: остальные сайты собираются дальше (#260)
    private async Task<JsonDocument?> LoadSearchAsync(string url, CancellationToken ct)
    {
        try
        {
            return await LoadStateAsync(url, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode is { } status)
        {
            throw Blocked($"ответ {(int)status} на поиск");
        }
    }

    public async Task<VacancyPageState> LoadDetailsAsync(Vacancy vacancy, CancellationToken ct)
    {
        JsonDocument? state;
        try
        {
            state = await LoadStateAsync($"vacancy/{vacancy.Id}", ct, vacancyPage: true);
        }
        catch (HttpRequestException e) when (e.StatusCode >= HttpStatusCode.InternalServerError)
        {
            return VacancyPageState.TemporaryError;
        }
        catch (EmployerPageException)
        {
            return VacancyPageState.External;
        }
        catch (ForbiddenVacancyException)
        {
            // Закрытая вакансия (скрыта, снята модерацией) отдаёт 403 всем, со входом и без (139119374, 2026-11-13, #99).
            // Отказ всему сбору — тоже 403: открылась главная — закрыта именно эта вакансия, иначе блокировка
            if (!await HomeOpensAsync(ct))
                throw Blocked("ответ 403");
            return VacancyPageState.Unavailable;
        }

        if (state is null)
            return VacancyPageState.Unavailable;

        using (state)
        {
            // Чужая страница с тем же JSON (вход, мягкий антибот) — не повод закрывать отклики
            if (!HhPageParser.ParseVacancy(state.RootElement, vacancy, _clock.GetUtcNow()))
                throw Blocked("на странице нет вакансии");

            return HhPageParser.IsArchived(state.RootElement) ? VacancyPageState.Archived : VacancyPageState.Available;
        }
    }

    // Карточка работодателя по его вакансии (#189): до двух страниц с обычной паузой сбора. null — вакансия или работодатель
    // не открылись. Капча и отказы — SourceBlockedException, как у сбора: дальше не идём
    public async Task<HhEmployer?> LoadEmployerAsync(string vacancyId, Func<CancellationToken, Task> pause, CancellationToken ct)
    {
        (int Id, string Category)? found;
        try
        {
            using var vacancy = await LoadStateAsync($"vacancy/{vacancyId}", ct, vacancyPage: true);
            found = vacancy is null ? null : HhPageParser.VacancyEmployer(vacancy.RootElement);
        }
        catch (Exception e) when (e is EmployerPageException or ForbiddenVacancyException)
        {
            // Закрытая вакансия и блокировка отвечают одинаково — 403: в обоих случаях больше ничего не запрашиваем
            return null;
        }

        if (found is not { } employer)
            return null;
        if (HhEmployer.IsPersonal(employer.Category))
            return new HhEmployer(employer.Id, "", employer.Category, "", "");

        await pause(ct);
        using var page = await LoadStateAsync($"employer/{employer.Id}", ct);
        return page is null ? null : HhPageParser.ParseEmployer(page.RootElement);
    }

    // null — 404. Капча, отказы и страница без данных (мягкий антибот, смена вёрстки) — SourceBlockedException:
    // такой ответ ничего не говорит о вакансии, по нему нельзя закрывать отклики как «вакансия недоступна»
    private async Task<JsonDocument?> LoadStateAsync(string url, CancellationToken ct, bool vacancyPage = false)
    {
        using var response = await SiteRequest.GetAsync(_http, url, Name, _collector, ct);
        // Раньше кода ответа: он уже не от hh.ru. С https на http HttpClient сам не переходит — адрес берётся из Location
        if (vacancyPage && Destination(response) is { } destination && HhPageParser.IsEmployerPage(destination))
            throw new EmployerPageException();

        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                return null;
            case HttpStatusCode.Forbidden when vacancyPage:
                throw new ForbiddenVacancyException();
            case HttpStatusCode.Forbidden:
            case HttpStatusCode.TooManyRequests:
                throw Blocked($"ответ {(int)response.StatusCode}");
        }

        if (IsCaptcha(response))
            throw Blocked("капча");
        response.EnsureSuccessStatusCode();
        return HhPageParser.ExtractState(await response.Content.ReadAsStringAsync(ct)) ?? throw Blocked("на странице нет данных");
    }

    // Контрольный запрос после 403 на странице вакансии: главная с данными страницы, без капчи
    private async Task<bool> HomeOpensAsync(CancellationToken ct)
    {
        using var response = await SiteRequest.GetAsync(_http, "", Name, _collector, ct);
        if (response.StatusCode != HttpStatusCode.OK || IsCaptcha(response))
            return false;

        using var state = HhPageParser.ExtractState(await response.Content.ReadAsStringAsync(ct));
        return state is not null;
    }

    private static Uri? Destination(HttpResponseMessage response) =>
        response.RequestMessage?.RequestUri is not { } url ? null
        : (int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location ? new Uri(url, location)
        : url;

    private static bool IsCaptcha(HttpResponseMessage response) =>
        response.RequestMessage?.RequestUri?.AbsolutePath.Contains("captcha", StringComparison.OrdinalIgnoreCase) == true;

    private SourceBlockedException Blocked(string reason) => new(Name, reason);

    // Страница вакансии увела на страницу работодателя (#94)
    private sealed class EmployerPageException : Exception;

    // 403 на странице вакансии: блокировка или закрытая вакансия — решает контрольный запрос в LoadDetailsAsync
    private sealed class ForbiddenVacancyException : Exception;
}