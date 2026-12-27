using System.Net;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Collecting;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Sources.Habr;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests;

// Хабр Карьера (#32): разметка ленты и страницы — по живым ответам 2026-12-22
public class HabrSourceTests
{
    private const string Feed = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rss version="2.0"><channel><title>Вакансии — Хабр Карьера</title>
          <item>
            <title>Требуется «Backend-разработчик «Платформа» C#» (Томск)</title>
            <description>Компания «Ромашка» ищет хорошего специалиста на вакансию «Backend-разработчик». Томск (Россия). Требуемые навыки: #middle, #PostgreSQL, #C#.</description>
            <author>Ромашка</author><pubDate>Tue, 13 Oct 2026 09:54:20 +0300</pubDate>
            <link>https://career.habr.com/vacancies/1000166574</link><guid>1000166574</guid>
          </item>
          <item>
            <title>Требуется «AQA (Python)» (от 75 000 до 90 000 ₽)</title>
            <description>Требуемые навыки: #junior, #Python.</description>
            <author>Другая</author><pubDate>Mon, 21 Dec 2026 09:28:34 +0300</pubDate>
            <link>https://career.habr.com/vacancies/1000166905</link><guid>1000166905</guid>
          </item>
          <item><title>Реклама</title><link>https://example.com/vacancies/1</link></item>
        </channel></rss>
        """;

    private static string Page(string vacancy) =>
        $"<html><body><script type=\"application/json\" data-ssr-state=\"true\">{{\"vacancy\":{vacancy}}}</script></body></html>";

    private const string VacancyJson = """
        {"id":1000166574,"title":"Backend-разработчик C#","remoteWork":true,"qualification":"Middle","archived":false,
         "publishedDate":{"date":"2026-12-16T12:47:59+03:00"},"company":{"title":"Ромашка"},
         "salary":{"from":190000,"to":210000,"currency":"rur"},"skills":[{"title":"Kafka"},{"title":"C#"}],
         "locations":[{"title":"Томск"},{"title":"Москва"}],
         "description":"<div>\n\n <h4>О нас</h4>\n\n\n </div><p>Пишем на <strong>ASP.NET</strong> &amp; PostgreSQL</p><ul><li>Docker</li></ul><p>Пишите: hr@romashka.ru, +7 (900) 123-45-67</p>"}
        """;

    private sealed class Site(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            var (status, body) = answer(request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static (HabrSource Source, Site Site) Create(HttpStatusCode status, string body) => Create(_ => (status, body));

    private static (HabrSource Source, Site Site) Create(Func<string, (HttpStatusCode, string)> answer)
    {
        var site = new Site(answer);
        return (new HabrSource(new HttpClient(site), Options.Create(new HabrOptions()),
            Options.Create(new CollectorOptions { DelayMinMs = 0, DelayMaxMs = 0 }), TimeProvider.System), site);
    }

    private static SearchProfile Search(string query, string? extraParams = null) =>
        SearchProfile.Create("dotnet", query, null, extraParams, null, true, sources: [VacancySites.Habr]);

    private static Vacancy Card() =>
        Vacancy.Create("habr-1000166574", "C#", "", "dotnet", DateTimeOffset.UtcNow, source: VacancySites.Habr);

    [Theory]
    [InlineData("C# разработчик", "C# разработчик")]
    [InlineData("NAME:(C# OR \".NET\") NOT 1С", "C#|.NET")]
    [InlineData("NAME:C# AND !DESCRIPTION:backend", "C# backend")]
    [InlineData("c# OR C#", "c#")]
    [InlineData("NOT php", "")]
    [InlineData("Node OR NOTES", "Node|NOTES")]
    public void Query_SplitIntoVariants(string query, string expected) => Assert.Equal(expected, string.Join('|', HabrQuery.Variants(query)));

    [Fact]
    public async Task Search_KeepsOnlyMatchingCards()
    {
        var (source, site) = Create(HttpStatusCode.OK, Feed);

        var page = await source.SearchAsync(Search("C#", "work_format=REMOTE"), 1, null, CancellationToken.None);

        var v = Assert.Single(page.Vacancies);
        Assert.Equal(("habr-1000166574", "habr", "Backend-разработчик «Платформа» C#", "Ромашка"), (v.Id, v.Source, v.Title, v.Company));
        Assert.Equal("https://career.habr.com/vacancies/1000166574", v.Url);
        Assert.Equal(new DateTimeOffset(2026, 10, 13, 6, 54, 20, TimeSpan.Zero), v.PublishedAt);
        Assert.Equal(["/vacancies/rss?q=C%23&type=all&page=2&remote=true"], site.Requests);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("experience=between3And6", false)]
    [InlineData("work_format=REMOTE&work_format=HYBRID", false)]
    [InlineData("experience=between3And6&work_format=REMOTE", true)]
    public async Task Search_RemoteOnlyFromHhParams(string? extraParams, bool remote)
    {
        var (source, site) = Create(HttpStatusCode.OK, Feed);
        await source.SearchAsync(Search("C#", extraParams), 0, null, CancellationToken.None);
        Assert.Equal(remote, Assert.Single(site.Requests).Contains("remote=true"));
    }

    [Fact]
    public async Task Search_VariantsMerged()
    {
        var (source, site) = Create(HttpStatusCode.OK, Feed);
        var page = await source.SearchAsync(Search("C# OR Python OR PostgreSQL"), 0, null, CancellationToken.None);
        Assert.Equal(3, site.Requests.Count);
        Assert.Equal(["habr-1000166574", "habr-1000166905"], page.Vacancies.Select(v => v.Id));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "")]
    [InlineData(HttpStatusCode.TooManyRequests, "")]
    [InlineData(HttpStatusCode.BadGateway, "")]
    [InlineData(HttpStatusCode.OK, "<html><body>Проверка браузера</body></html>")]
    [InlineData(HttpStatusCode.OK, "<html><br></html>")]
    public async Task Search_NotFeed_Blocked(HttpStatusCode status, string body)
    {
        var (source, _) = Create(status, body);
        var error = await Assert.ThrowsAsync<SourceBlockedException>(() => source.SearchAsync(Search("C#"), 0, null, CancellationToken.None));
        Assert.Equal(source.Name, error.SourceName);
    }

    [Fact]
    public async Task NetworkFailure_BlocksOnlyThisSite()
    {
        var (source, _) = Create(_ => throw new HttpRequestException("нет сети"));
        await Assert.ThrowsAsync<SourceUnreachableException>(() => source.SearchAsync(Search("C#"), 0, null, CancellationToken.None));
    }

    [Fact]
    public async Task Details_FilledFromPage_WithoutContacts()
    {
        var (source, site) = Create(HttpStatusCode.OK, Page(VacancyJson));
        var v = Card();

        Assert.Equal(VacancyPageState.Available, await source.LoadDetailsAsync(v, CancellationToken.None));

        Assert.Equal(["/vacancies/1000166574"], site.Requests);
        Assert.Equal(("Backend-разработчик C#", "Ромашка", "Томск, Москва", "Удалённо", "Middle"), (v.Title, v.Company, v.Area, v.WorkFormat, v.WorkExperience));
        Assert.Equal((190000, 210000, "RUR"), (v.SalaryFrom!.Value, v.SalaryTo!.Value, v.SalaryCurrency));
        Assert.StartsWith("О нас\n\nПишем на ASP.NET", System.Text.RegularExpressions.Regex.Replace(v.Description, " +", " "));
        Assert.Contains("- Docker", v.Description);
        Assert.Contains("Kafka", v.Stack);
        Assert.DoesNotContain("romashka.ru", v.Description);
        Assert.DoesNotContain("123-45-67", v.Description);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "", VacancyPageState.Unavailable)]
    [InlineData(HttpStatusCode.Gone, "", VacancyPageState.Archived)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "", VacancyPageState.TemporaryError)]
    public async Task Details_State(HttpStatusCode status, string body, VacancyPageState expected) =>
        Assert.Equal(expected, await Create(status, body).Source.LoadDetailsAsync(Card(), CancellationToken.None));

    [Fact]
    public async Task Details_ArchivedByFlag()
    {
        var (source, _) = Create(HttpStatusCode.OK, Page("""{"id":1000166574,"title":"C#","archived":true}"""));
        Assert.Equal(VacancyPageState.Archived, await source.LoadDetailsAsync(Card(), CancellationToken.None));
    }

    // Капча или чужая вакансия вместо нужной ничего не говорит о вакансии: отклик ждёт
    [Theory]
    [InlineData(HttpStatusCode.OK, "<html></html>")]
    [InlineData(HttpStatusCode.OK, """<script type="application/json" data-ssr-state="true">{"vacancy":{"id":5,"title":"C#"}}</script>""")]
    [InlineData(HttpStatusCode.Forbidden, "")]
    public async Task Details_WrongPage_Blocked(HttpStatusCode status, string body) =>
        await Assert.ThrowsAsync<SourceBlockedException>(() => Create(status, body).Source.LoadDetailsAsync(Card(), CancellationToken.None));

    [Theory]
    [InlineData("Резюме на job.hr@corp-site.com", "Резюме на [контакт скрыт]")]
    [InlineData("Пишите в телеграм @hr_anna!", "Пишите в телеграм [контакт скрыт]!")]
    [InlineData("https://t.me/hr_bot?start=1 ждёт", "[контакт скрыт] ждёт")]
    [InlineData("тел. 8 900 123 45 67", "тел. [контакт скрыт]")]
    [InlineData("@Transactional, @angular/core, .NET 8, от 190 000 до 210 000", "@Transactional, @angular/core, .NET 8, от 190 000 до 210 000")]
    public void Contacts_Hidden_TechnologyKept(string text, string expected) => Assert.Equal(expected, HabrPageParser.WithoutContacts(text));

    [Theory]
    [InlineData("C#/.NET-разработчик", "Разработчик C# / .NET", true)]
    [InlineData(".Net dev.", ".NET-разработчик", true)]
    [InlineData("Senior C# разработчик", "C# разработчик", false)]
    [InlineData(".NET разработчик", "C# разработчик", false)]
    public void TitleKey_IgnoresOrderAndPunctuation(string a, string b, bool same) =>
        Assert.Equal(same, SkipOtherSiteTwinsStep.TitleKey(a) == SkipOtherSiteTwinsStep.TitleKey(b));
}
