using System.Net;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Sources.Hh;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests;

public class HhSourceTests
{
    // Страница hh.ru: JSON состояния лежит HTML-экранированным в <template id="HH-Lux-InitialState">
    private static string Page(string json) =>
        $"<html><body><template style=\"display:none\" id=\"HH-Lux-InitialState\">{WebUtility.HtmlEncode(json)}</template></body></html>";

    private static Vacancy Card(string id, string title) =>
        Vacancy.Create(id, title, $"https://hh.ru/vacancy/{id}", "dotnet", DateTimeOffset.UtcNow);

    private const string SearchJson = """
        {"vacancySearchResult":{"vacancies":[
          {"vacancyId":101,"name":"C# разработчик","company":{"name":"Acme"},"area":{"name":"Москва"},
           "compensation":{"from":200000,"to":300000,"currencyCode":"RUR"},
           "workFormats":[{"workFormatsElement":["REMOTE","HYBRID"]}],"userTestPresent":true},
          {"vacancyId":102,"name":"PHP разработчик","company":{"name":"Beta"},"area":{"name":"Тверь"}}
        ]}}
        """;

    private const string VacancyJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":101,"name":"Senior C# разработчик","description":"<p>Пишем на <strong>ASP.NET</strong> &amp; PostgreSQL</p><ul><li>Docker</li></ul>",
          "keySkills":["Kafka"],"workFormats":["REMOTE"],"publicationTimeIso":"2026-10-05T21:35:34.795+03:00",
          "compensation":{"from":250000,"currencyCode":"RUR"}}}}}
        """;

    [Fact]
    public void Search_ParsesCards()
    {
        using var state = HhPageParser.ExtractState(Page(SearchJson))!;
        var list = HhPageParser.ParseSearch(state.RootElement, "dotnet", DateTimeOffset.UtcNow)!;

        Assert.Equal(["101", "102"], list.Select(v => v.Id));
        var v = list[0];
        Assert.Equal(("C# разработчик", "Acme", "Москва"), (v.Title, v.Company, v.Area));
        Assert.Equal((200000, 300000, "RUR"), (v.SalaryFrom!.Value, v.SalaryTo!.Value, v.SalaryCurrency));
        Assert.Equal("Удалённо, Гибрид", v.WorkFormat);
        Assert.True(v.HasTest);
        Assert.Equal("https://hh.ru/vacancy/101", v.Url);
        Assert.Equal("dotnet", v.SearchName);
        Assert.False(list[1].HasTest);
    }

    [Fact]
    public void Search_WithZeroResults_IgnoresFillerVacancies()
    {
        using var state = HhPageParser.ExtractState(Page("""
            {"vacancySearchResult":{"totalResults":0,"vacancies":[{"vacancyId":201,"name":"Ведущий менеджер маркетплейса"}]}}
            """))!;

        Assert.Empty(HhPageParser.ParseSearch(state.RootElement, "dotnet", DateTimeOffset.UtcNow)!);
    }

    [Fact]
    public void Vacancy_AddsDescriptionStackAndDate()
    {
        var v = Card("101", "C# разработчик");
        using var state = HhPageParser.ExtractState(Page(VacancyJson))!;

        Assert.True(HhPageParser.ParseVacancy(state.RootElement, v, DateTimeOffset.UtcNow));
        Assert.Equal("Senior C# разработчик", v.Title);
        Assert.Contains("ASP.NET & PostgreSQL", v.Description);
        Assert.Contains("- Docker", v.Description);
        Assert.Contains("C#", v.Stack);
        Assert.Contains("Kafka", v.Stack);
        Assert.Equal("Удалённо", v.WorkFormat);
        Assert.Equal(250000, v.SalaryFrom);
        Assert.Equal(new DateTimeOffset(2026, 10, 5, 21, 35, 34, 795, TimeSpan.FromHours(3)), v.PublishedAt);
        Assert.Equal(TimeSpan.Zero, v.PublishedAt.Offset);
    }

    // Структура живых страниц 138757991 и 139198060 (2026-11-09), только нужные поля
    private const string JuniorJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":138757991,"name":"Junior C#/.Net Developer","description":"<p>ASP.NET Core</p>",
          "workExperience":"between1And3","internship":false}}}}
        """;

    private const string InternJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":139198060,"name":"Java разработчик/Java Developer (стажер)","description":"<p>Java</p>",
          "workExperience":"noExperience","internship":true}}}}
        """;

    private const string NoExperienceJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":1,"name":"Junior","description":"","workExperience":"noExperience","internship":false}}}}
        """;

    [Theory]
    [InlineData(JuniorJson, "between1And3", false)]
    [InlineData(InternJson, Vacancy.Internship, true)]
    [InlineData(NoExperienceJson, Vacancy.NoExperience, true)]
    [InlineData(VacancyJson, null, false)]
    public void Vacancy_ReadsWorkExperienceAndInternship(string json, string? experience, bool entryLevel)
    {
        var v = Card("1", "x");
        using var state = HhPageParser.ExtractState(Page(json))!;

        Assert.True(HhPageParser.ParseVacancy(state.RootElement, v, DateTimeOffset.UtcNow));

        Assert.Equal((experience, entryLevel), (v.WorkExperience, v.EntryLevel));
    }

    [Fact]
    public void PageWithoutState_OrWithoutResults_IsNotParsed()
    {
        Assert.Null(HhPageParser.ExtractState("<html>Подтвердите, что вы не робот</html>"));
        using var state = HhPageParser.ExtractState(Page("""{"other":1}"""))!;
        Assert.Null(HhPageParser.ParseSearch(state.RootElement, "x", DateTimeOffset.UtcNow));
        Assert.False(HhPageParser.ParseVacancy(state.RootElement, Card("1", "x"), DateTimeOffset.UtcNow));
    }

    // Число откликов (#148), живые страницы 2026-11-20 без входа, только нужные поля: в выдаче responsesCount бывает устаревшим
    // (139705653: 14 при 176), на странице два поля расходятся (139181359: 1099 и 1054) — берётся большее
    private const string ResponsesSearchJson = """
        {"vacancySearchResult":{"vacancies":[
          {"vacancyId":139705653,"name":"C# разработчик","responsesCount":14,"totalResponsesCount":176},
          {"vacancyId":138723123,"name":"Backend","responsesCount":0,"totalResponsesCount":1536},
          {"vacancyId":3,"name":"Без числа"},
          {"vacancyId":4,"name":"Не число","totalResponsesCount":"много"}
        ]}}
        """;

    private const string ResponsesPageJson = """
        {"vacancyView":{"vacancyFull":{
          "vacancy":{"vacancyId":139181359,"name":"C# разработчик","description":"<p>C#</p>"},
          "extraVacancyFields":{"totalResponsesCount":1054,"vacancyResponsesCount":1099}}}}
        """;

    [Fact]
    public void Search_ReadsResponsesCount_LargerOfTwoFields()
    {
        var at = new DateTimeOffset(2026, 11, 20, 17, 0, 0, TimeSpan.Zero);
        using var state = HhPageParser.ExtractState(Page(ResponsesSearchJson))!;
        var list = HhPageParser.ParseSearch(state.RootElement, "dotnet", at)!;

        Assert.Equal([176, 1536, null, null], list.Select(v => v.ResponsesAtCollect));
        Assert.Equal([at, at, null, null], list.Select(v => v.ResponsesAtCollectAt));
    }

    [Fact]
    public void Vacancy_ReadsResponsesCount_FromExtraFields()
    {
        var v = Card("139181359", "x");
        var at = new DateTimeOffset(2026, 11, 20, 17, 5, 0, TimeSpan.Zero);
        using var state = HhPageParser.ExtractState(Page(ResponsesPageJson))!;

        Assert.True(HhPageParser.ParseVacancy(state.RootElement, v, at));
        Assert.Equal((1099, at), (v.ResponsesAtCollect, v.ResponsesAtCollectAt));
    }

    // Страница без числа не стирает число из выдачи
    [Fact]
    public void Vacancy_WithoutResponses_KeepsCardCount()
    {
        var v = Card("101", "x");
        var cardAt = new DateTimeOffset(2026, 11, 20, 17, 0, 0, TimeSpan.Zero);
        v.RecordResponses(176, cardAt);
        using var state = HhPageParser.ExtractState(Page(VacancyJson))!;

        Assert.True(HhPageParser.ParseVacancy(state.RootElement, v, cardAt.AddMinutes(1)));
        Assert.Equal((176, cardAt), (v.ResponsesAtCollect, v.ResponsesAtCollectAt));
    }

    private sealed class StubHandler(HttpStatusCode status, string body = "", string? finalPath = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            // Имитирует редирект: итоговый адрес запроса — тот, куда привёл hh.ru
            if (finalPath is not null) request.RequestUri = new Uri(request.RequestUri!, finalPath);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body), RequestMessage = request });
        }
    }

    private static HhWebSource Source(HttpStatusCode status, string body = "", string? finalPath = null) =>
        new(new HttpClient(new StubHandler(status, body, finalPath)), Options.Create(new HhOptions()), NoPauses, TimeProvider.System);

    private static readonly IOptions<CollectorOptions> NoPauses = Options.Create(new CollectorOptions { DelayMinMs = 0, DelayMaxMs = 0 });

    private static readonly SearchProfile Search = SearchProfile.Create("dotnet", "C#", null, null, null, true);

    [Fact]
    public async Task Source_ReturnsSearchAndDetails()
    {
        Assert.Equal(2, (await Source(HttpStatusCode.OK, Page(SearchJson)).SearchAsync(Search, 0, null, default)).Vacancies.Count);
        Assert.Equal(VacancyPageState.Available, await Source(HttpStatusCode.OK, Page(VacancyJson)).LoadDetailsAsync(Card("101", "x"), default));
        Assert.Equal(VacancyPageState.Unavailable, await Source(HttpStatusCode.NotFound).LoadDetailsAsync(Card("1", "x"), default));
    }

    private sealed class CapturingHandler(string body) : HttpMessageHandler
    {
        public string? Url { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri!.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body), RequestMessage = request });
        }
    }

    // #161: части выдачи — по требуемому опыту; поиск, уже суженный по опыту, не делится
    [Fact]
    public async Task Source_SplitsByExperience_AndReadsTotal()
    {
        var handler = new CapturingHandler(Page("""{"vacancySearchResult":{"totalResults":2345,"vacancies":[{"vacancyId":1,"name":"C#"}]}}"""));
        var source = new HhWebSource(new HttpClient(handler), Options.Create(new HhOptions()), NoPauses, TimeProvider.System);

        var parts = source.Parts(Search);
        var page = await source.SearchAsync(Search, 2, parts[1], default);

        Assert.Equal((4, 2345, 1), (parts.Count, page.Total, page.Vacancies.Count));
        Assert.EndsWith("&experience=between1And3", handler.Url);
        Assert.Empty(source.Parts(SearchProfile.Create("mid", "C#", null, "work_format=REMOTE&experience=between1And3", null, true)));
    }

    // Живые страницы 138137097 (в архиве) и 138922163 (открыта), 2026-11-10: status и closedForApplicants — как есть, остальное сокращено
    private const string ArchivedJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":138137097,"name":"Senior .NET-разработчик","description":"<p>ASP.NET Core</p>",
          "status":{"archived":true,"disabled":false,"hiddenInArchive":false,"premoderationStatus":"APPROVED","approved":true,"moderatePriorityScore":0},
          "closedForApplicants":false}}}}
        """;

    private const string OpenJson = """
        {"vacancyView":{"vacancyFull":{"vacancy":{
          "vacancyId":138922163,"name":"Разработчик ASP.NET","description":"<p>ASP.NET Core</p>",
          "status":{"archived":false,"disabled":false,"hiddenInArchive":false,"premoderationStatus":"APPROVED","approved":true,"moderatePriorityScore":0},
          "closedForApplicants":false}}}}
        """;

    [Theory]
    [InlineData(ArchivedJson, VacancyPageState.Archived)]
    [InlineData(OpenJson, VacancyPageState.Available)]
    [InlineData(VacancyJson, VacancyPageState.Available)]
    public async Task Source_ArchiveOnlyByStatusFlag(string json, VacancyPageState expected) =>
        Assert.Equal(expected, await Source(HttpStatusCode.OK, Page(json)).LoadDetailsAsync(Card("1", "x"), default));

    // Подробности разбираются и у архивной: подтверждённая карточка не должна остаться с текстом клиента
    [Fact]
    public async Task Source_ArchivedPage_StillFillsCard()
    {
        var card = Card("1", "x");

        await Source(HttpStatusCode.OK, Page(ArchivedJson)).LoadDetailsAsync(card, default);

        Assert.Equal(("Senior .NET-разработчик", "ASP.NET Core"), (card.Title, card.Description));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Source_ServerError_IsTemporary_NotUnavailable(HttpStatusCode status) =>
        Assert.Equal(VacancyPageState.TemporaryError, await Source(status).LoadDetailsAsync(Card("1", "x"), default));

    // Источников несколько: ошибка выдачи hh.ru останавливает его, а не весь проход (#260)
    [Fact]
    public async Task Source_ServerErrorOnSearch_StopsOnlyThisSite()
    {
        var error = await Assert.ThrowsAsync<SourceBlockedException>(() => Source(HttpStatusCode.BadGateway).SearchAsync(Search, 0, null, default));
        Assert.Equal(("hh.ru", "ответ 502 на поиск"), (error.SourceName, error.Reason));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.OK, "/account/captcha?backurl=x")]
    public async Task Source_Blocked_StopsCollection(HttpStatusCode status, string? finalPath) =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(status, Page(SearchJson), finalPath).SearchAsync(Search, 0, null, default));

    [Fact]
    public async Task Source_PageWithoutResults_IsBlocked() =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(HttpStatusCode.OK, "<html></html>").SearchAsync(Search, 0, null, default));

    // Страница без данных ничего не говорит о вакансии: отклик нельзя закрыть как «вакансия недоступна» (#59)
    [Fact]
    public async Task Source_VacancyPageWithoutState_IsBlocked_NotUnavailable() =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(HttpStatusCode.OK, "<html></html>").LoadDetailsAsync(Card("1", "x"), default));

    // JSON есть, вакансии нет (вход, мягкий антибот): отклик закрывать нельзя
    [Fact]
    public async Task Source_VacancyPageWithoutVacancy_IsBlocked_NotUnavailable() =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(HttpStatusCode.OK, Page("""{"other":1}""")).LoadDetailsAsync(Card("1", "x"), default));

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.OK, "/account/captcha?backurl=x")]
    public async Task Source_BlockedOnArchivedPage_NotArchived(HttpStatusCode status, string? finalPath) =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(status, Page(ArchivedJson), finalPath).LoadDetailsAsync(Card("1", "x"), default));

    // #94, живая выдача 2026-12-22, только нужные поля: Пятёрочка и Магнит уводят на страницу работодателя,
    // Дикси — на другую вакансию hh.ru, откликаться надо на неё
    [Fact]
    public async Task Source_CardRedirects_ExternalOrOtherVacancy()
    {
        var page = await Source(HttpStatusCode.OK, Page("""
            {"vacancySearchResult":{"vacancies":[
              {"vacancyId":140503155,"name":"Работник на склад","immediateRedirectUrl":"http://hh.ru/article/34507?utm_source=hh_lead_gen&utm_redirect_vacancy_id=140503155"},
              {"vacancyId":140171093,"name":"Курьер","immediateRedirectUrl":"https://hh.ru/vrsurvey/courier_magnit?utm_source=hh_lead_gen"},
              {"vacancyId":140916129,"name":"Продавец","immediateRedirectUrl":"https://hh.ru/vacancy/137677773?utm_redirect_vacancy_id=140916129","immediateRedirectVacancyId":137677773},
              {"vacancyId":202,"name":"C# разработчик","immediateRedirectUrl":""},
              {"vacancyId":203,"name":"PHP разработчик"}
            ]}}
            """)).SearchAsync(Search, 0, null, default);

        Assert.Equal(["140503155", "140171093", "137677773", "202", "203"], page.Vacancies.Select(v => v.Id));
        Assert.Equal(["140171093", "140503155"], page.External!.Order());
    }

    // Страница такой вакансии — 301 на страницу работодателя; с https на http HttpClient сам не переходит
    [Theory]
    [InlineData("http://hh.ru/article/34507?utm_source=hh_lead_gen", VacancyPageState.External)]
    [InlineData("https://rabota.example.ru/apply", VacancyPageState.External)]
    public async Task Source_VacancyRedirectsToEmployer_IsExternal(string location, VacancyPageState expected)
    {
        Assert.Equal(expected, await new HhWebSource(new HttpClient(new RedirectHandler(location)), Options.Create(new HhOptions()), NoPauses, TimeProvider.System)
            .LoadDetailsAsync(Card("140503155", "x"), default));
        // Переход уже выполнен HttpClient: чужой сайт мог ответить и ошибкой
        Assert.Equal(expected, await Source(HttpStatusCode.Forbidden, "", location).LoadDetailsAsync(Card("1", "x"), default));
    }

    // Вход и капча — не страница работодателя: отклик закрывать нельзя
    [Theory]
    [InlineData("/account/login?backurl=x")]
    [InlineData("/account/captcha?backurl=x")]
    public async Task Source_VacancyRedirectsToLoginOrCaptcha_IsBlocked(string path) =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Source(HttpStatusCode.OK, "<html></html>", path).LoadDetailsAsync(Card("1", "x"), default));

    private sealed class RedirectHandler(string location) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = new HttpResponseMessage(HttpStatusCode.MovedPermanently) { RequestMessage = request };
            response.Headers.Location = new Uri(location);
            return Task.FromResult(response);
        }
    }

    // Страница вакансии и главная отвечают по-разному: главная — контрольный запрос после 403 (#99)
    private sealed class RouteHandler(HttpStatusCode vacancy, HttpStatusCode home, string? homePath = null) : HttpMessageHandler
    {
        public int HomeRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var isHome = request.RequestUri!.AbsolutePath == "/";
            if (isHome)
            {
                HomeRequests++;
                if (homePath is not null) request.RequestUri = new Uri(request.RequestUri, homePath);
            }
            var status = isHome ? home : vacancy;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Page("""{"x":1}""")), RequestMessage = request });
        }
    }

    // Закрытая вакансия отдаёт 403 всем, а главная открывается: вакансия недоступна, сбор идёт дальше
    [Fact]
    public async Task Source_ForbiddenVacancy_HomeOpens_IsUnavailable()
    {
        var handler = new RouteHandler(HttpStatusCode.Forbidden, HttpStatusCode.OK);
        var source = new HhWebSource(new HttpClient(handler), Options.Create(new HhOptions()), NoPauses, TimeProvider.System);

        Assert.Equal(VacancyPageState.Unavailable, await source.LoadDetailsAsync(Card("139119374", "x"), default));
        Assert.Equal(1, handler.HomeRequests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, null)]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.OK, "/account/captcha?backurl=x")]
    public async Task Source_ForbiddenVacancy_HomeBlocked_StopsCollection(HttpStatusCode home, string? homePath)
    {
        var handler = new RouteHandler(HttpStatusCode.Forbidden, home, homePath);
        var source = new HhWebSource(new HttpClient(handler), Options.Create(new HhOptions()), NoPauses, TimeProvider.System);

        await Assert.ThrowsAsync<SourceBlockedException>(() => source.LoadDetailsAsync(Card("1", "x"), default));
    }

    // 403 на выдаче — по-прежнему блокировка, без контрольного запроса
    [Fact]
    public async Task Source_ForbiddenSearch_NoHomeCheck()
    {
        var handler = new RouteHandler(HttpStatusCode.Forbidden, HttpStatusCode.OK);
        var source = new HhWebSource(new HttpClient(handler), Options.Create(new HhOptions()), NoPauses, TimeProvider.System);

        await Assert.ThrowsAsync<SourceBlockedException>(() => source.SearchAsync(Search, 0, null, default));
        Assert.Equal(0, handler.HomeRequests);
    }
}
