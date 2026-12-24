using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HhAutoApplier.Application.Commands.Vacancies;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

[Collection(ApiCollection.Name)]
public class ApiTests(ApiFactory factory) : IAsyncLifetime
{
    [Fact]
    public async Task Collect_RegionalDuplicates_KeepTheFirstRemoteApplication()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "regions", query = "dotnet" })).EnsureSuccessStatusCode();
        foreach (var id in new[] { "501", "502", "503", "504" })
            factory.Source.Add(id, "Backend C# разработчик", "Разработка на .NET и PostgreSQL");
        factory.Source.RegionalCards["501"] = ("Москва", Vacancy.RemoteWorkFormat);
        factory.Source.RegionalCards["502"] = ("Тверь", Vacancy.RemoteWorkFormat);
        factory.Source.RegionalCards["503"] = ("Тверь", "Гибрид");
        factory.Source.RegionalCards["504"] = ("Москва", Vacancy.RemoteWorkFormat);

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        var list = await api.GetFromJsonAsync<JsonElement>("/api/vacancies");
        Assert.Equal(new[] { "501", "503", "504" }, list.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Order());
        var original = list.EnumerateArray().Single(item => item.GetProperty("id").GetString() == "501");
        Assert.Equal("Тверь", Assert.Single(original.GetProperty("otherRegions").EnumerateArray()).GetProperty("region").GetString());
        Assert.Equal("501", await factory.WithDbAsync(db => db.JobApplications.Where(item => item.VacancyId == "502")
            .Select(item => item.DuplicateOfVacancyId).SingleAsync()));
        Assert.Equal(HttpStatusCode.Conflict, (await api.PostAsJsonAsync("/api/vacancies/502/status", new { status = "Queued" })).StatusCode);
    }
    // #158: гибрид и смешанный формат в разных городах — один отклик; только офис и другой формат не склеиваются
    [Fact]
    public async Task Collect_HybridInSeveralCities_IsOneApplication()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "hybrid", query = "dotnet" })).EnsureSuccessStatusCode();
        (string Id, string Region, string Format)[] cards =
        [
            ("511", "Москва", "Гибрид"), ("512", "Тверь", "Гибрид"), ("513", "Казань", "Удалённо"),
            ("514", "Москва", "На месте работодателя, Удалённо"), ("515", "Тверь", "На месте работодателя, Удалённо"),
            ("516", "Москва", "На месте работодателя"), ("517", "Тверь", "На месте работодателя"),
        ];
        foreach (var (id, region, format) in cards)
        {
            factory.Source.Add(id, "Backend C# разработчик", "Разработка на .NET и PostgreSQL");
            factory.Source.RegionalCards[id] = (region, format);
        }

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();

        var originals = await factory.WithDbAsync(db => db.JobApplications.ToDictionaryAsync(a => a.VacancyId, a => a.DuplicateOfVacancyId));
        Assert.Equal(("511", "514"), (originals["512"], originals["515"]));
        Assert.All(new[] { "511", "513", "514", "516", "517" }, id => Assert.Null(originals[id]));
    }

    // #97: правило «не больше N откликов» — новые отсеиваются, ждущие уходят из очереди, когда вакансия набрала больше; решение человека важнее
    [Fact]
    public async Task Collect_MaxResponses_SkipsCrowded_ButKeepsConfirmedByUser()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "crowd", query = "dotnet", rules = new { maxResponses = 100 } })).EnsureSuccessStatusCode();
        foreach (var id in new[] { "521", "522", "523" })
            factory.Source.Add(id, $"C# разработчик {id}", $"Разработка на .NET {id}");
        (factory.Source.SearchResponses["521"], factory.Source.SearchResponses["522"]) = (100, 101);
        async Task<JsonElement> Get(string id) => (await api.GetFromJsonAsync<JsonElement>("/api/vacancies"))
            .EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        Assert.Equal("Queued", (await Get("521")).GetProperty("status").GetString());
        Assert.Equal("Queued", (await Get("523")).GetProperty("status").GetString());
        var crowded = await Get("522");
        Assert.Equal(("Skipped", "откликов 101, больше 100"), (crowded.GetProperty("status").GetString(), crowded.GetProperty("statusReason").GetString()));

        // Человек вернул 522 в очередь; 521 тем временем набрала больше предела
        (await api.PostAsJsonAsync("/api/vacancies/522/status", new { status = "Queued" })).EnsureSuccessStatusCode();
        (factory.Source.SearchResponses["521"], factory.Source.SearchResponses["522"]) = (600, 700);
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();

        var grown = await Get("521");
        Assert.Equal(("Skipped", "откликов 600, больше 100"), (grown.GetProperty("status").GetString(), grown.GetProperty("statusReason").GetString()));
        Assert.Equal((100, 600), (grown.GetProperty("responsesAtCollect").GetInt32(), grown.GetProperty("responsesNow").GetInt32()));
        Assert.Equal("Queued", (await Get("522")).GetProperty("status").GetString());
    }

    // #94: отклик на сайте работодателя — в «Отсеянные» с причиной, без оценки; переоценка причину не снимает
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Collect_ExternalResponse_IsSkippedWithReason(bool seenInSearch)
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "external", query = "dotnet" })).EnsureSuccessStatusCode();
        factory.Source.Add("541", "C# разработчик", "Разработка на .NET");
        (seenInSearch ? factory.Source.ExternalCards : factory.Source.ExternalPages).Add("541");

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        async Task<(string?, string?)> State()
        {
            var v = Assert.Single((await api.GetFromJsonAsync<JsonElement>("/api/vacancies")).EnumerateArray());
            return (v.GetProperty("status").GetString(), v.GetProperty("statusReason").GetString());
        }
        Assert.Equal(("Skipped", "отклик только на сайте работодателя"), await State());
        Assert.Equal(seenInSearch ? 0 : 1, factory.Source.DetailsLoaded);

        factory.Llm.Configured = true;
        (await api.PostAsync("/api/vacancies/541/reevaluate", null)).EnsureSuccessStatusCode();
        Assert.Equal(("Skipped", "отклик только на сайте работодателя"), await State());
        Assert.Equal(0, factory.Llm.Calls);
    }

    // #161: выдача длиннее предела источника листается по частям, но не чаще раза в сутки
    [Fact]
    public async Task Collect_MoreThanSourceLimit_GoesByParts_OnceADay()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "long", query = "dotnet" })).EnsureSuccessStatusCode();
        factory.Source.Add("531", "C# разработчик", "Первая страница");
        factory.Source.Add("532", "Старший C# разработчик", "Видно только по частям");
        factory.Source.OnlyInPart["532"] = "1";
        factory.Source.Total = 2000;
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        Assert.Empty(factory.Source.PartsRequested);

        factory.Source.Total = 2001;
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        Assert.Equal(["0:0", "0:1", "1:0", "1:1"], factory.Source.PartsRequested);
        Assert.True(await factory.WithDbAsync(db => db.JobApplications.AnyAsync(a => a.VacancyId == "532")));

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        Assert.Equal(4, factory.Source.PartsRequested.Count);
    }

    // #161: выдача листается блоками дальше 20 страниц, пока не кончится, но не дальше предела
    [Fact]
    public async Task Collect_PagesPastFirstBlock_UntilResultsEnd()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "blocks", query = "dotnet" })).EnsureSuccessStatusCode();
        for (var page = 0; page <= 41; page++)
            factory.Source.Add($"8{page:00}", $"C# разработчик {page}", $"Описание {page}", page);

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        var ids = (await api.GetFromJsonAsync<JsonElement>("/api/vacancies?take=500")).EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()).ToHashSet();
        Assert.Contains("825", ids);
        Assert.Contains("839", ids);
        Assert.DoesNotContain("840", ids);
    }

    // #176: у каждой страницы выдачи свой контекст — резюме, добавленное во время прохода, участвует в оценке со следующей страницы
    [Fact]
    public async Task Collect_ResumeSavedDuringPass_IsUsedOnNextPage()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "steps", query = "cobol" })).EnsureSuccessStatusCode();
        factory.Source.Add("901", "Cobol разработчик", "Банк");
        factory.Source.Add("902", "Cobol программист", "Страхование", page: 1);
        factory.Source.WhileLoadingDetails = async id =>
        {
            if (id == "901")
                (await api.PutAsJsonAsync("/api/resumes", new { name = "Cobol", match = "Cobol", keywords = new[] { "cobol" } })).EnsureSuccessStatusCode();
        };

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();

        var list = (await api.GetFromJsonAsync<JsonElement>("/api/vacancies?take=200")).EnumerateArray().ToList();
        string? Resume(string id) => list.Single(v => v.GetProperty("id").GetString() == id).GetProperty("resumeProfile").GetString();
        Assert.NotEqual("Cobol", Resume("901"));
        Assert.Equal("Cobol", Resume("902"));
    }

    [Theory]
    [InlineData(0, 20, false)]
    [InlineData(19, 20, false)]
    [InlineData(20, 20, true)]
    [InlineData(40, 20, true)]
    [InlineData(20, 0, false)]
    public void Collect_BlockStart(int page, int block, bool expected) =>
        Assert.Equal(expected, HhAutoApplier.Application.Commands.Collecting.CollectVacanciesCommandHandler.IsBlockStart(page, block));

    // #158: повторная публикация уже отправленной вакансии не идёт в очередь — ни новая, ни ждущая в очереди
    [Fact]
    public async Task Collect_Repost_OfSentVacancy_IsSkipped()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "reposts", query = "dotnet" })).EnsureSuccessStatusCode();
        foreach (var id in new[] { "701", "702" })
        {
            factory.Source.Add(id, "Backend C# разработчик", "Разработка на .NET и PostgreSQL в команде платежей");
            factory.Source.RegionalCards[id] = ("Москва", "Гибрид");
        }

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        async Task<JsonElement> Get(string id) => (await api.GetFromJsonAsync<JsonElement>("/api/vacancies"))
            .EnumerateArray().Single(item => item.GetProperty("id").GetString() == id);
        Assert.Equal("Queued", (await Get("701")).GetProperty("status").GetString());
        Assert.Equal("Queued", (await Get("702")).GetProperty("status").GetString());

        // Отклик на 701 убирает из очереди такую же 702
        (await api.PostAsJsonAsync("/api/vacancies/701/status", new { status = "Applied" })).EnsureSuccessStatusCode();
        var twin = await Get("702");
        Assert.Equal("Skipped", twin.GetProperty("status").GetString());
        Assert.Contains("701", twin.GetProperty("statusReason").GetString());

        // Новая публикация того же текста — сразу пропуск, без оценки; пробелы и регистр описания не важны (#177)
        factory.Source.Add("703", "Backend C# разработчик", " разработка на .NET  и\nPostgreSQL в команде Платежей ");
        factory.Source.RegionalCards["703"] = ("Тверь", "Гибрид");
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        var repost = await Get("703");
        Assert.Equal("Skipped", repost.GetProperty("status").GetString());
        Assert.StartsWith("повторная публикация", repost.GetProperty("statusReason").GetString());

        // Вручную можно вернуть
        (await api.PostAsJsonAsync("/api/vacancies/703/status", new { status = "Queued" })).EnsureSuccessStatusCode();
    }

    // #177: ждущий отклик на вакансию, собранную до появления хэша, тоже находит отправленного двойника — после дозаполнения при старте
    [Fact]
    public async Task Collect_Repost_OldRowsWithoutHash_AreFilledAndSwept()
    {
        var api = factory.CreateApiClient();
        (await api.PutAsJsonAsync("/api/searches", new { name = "reposts", query = "dotnet" })).EnsureSuccessStatusCode();
        factory.Source.Add("711", "Backend C# разработчик", "Описание вакансии одно и то же");
        factory.Source.Add("712", "Backend C# разработчик", "Описание  вакансии одно и ТО ЖЕ");
        foreach (var id in new[] { "711", "712" })
            factory.Source.RegionalCards[id] = ("Москва", "Гибрид");
        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            UPDATE "Vacancies" SET "DescriptionHash" = NULL;
            UPDATE "JobApplications" SET "Status" = 'Applied', "AppliedAt" = now() WHERE "VacancyId" = '711'
            """));

        Assert.Equal(2, await factory.WithDbAsync(db => new FillDescriptionHashesCommandHandler(db).Handle(new FillDescriptionHashesCommand())));
        Assert.Equal(0, await factory.WithDbAsync(db => new FillDescriptionHashesCommandHandler(db).Handle(new FillDescriptionHashesCommand())));

        (await api.PostAsync("/api/collect", null)).EnsureSuccessStatusCode();
        Assert.Equal(VacancyStatus.Skipped, await factory.WithDbAsync(db => db.JobApplications.Where(a => a.VacancyId == "712").Select(a => a.Status).SingleAsync()));
    }

    private readonly HttpClient _api = factory.CreateApiClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<int> SaveSearch(string name = "dotnet", params string[] exclude)
    {
        var res = await _api.PutAsJsonAsync("/api/searches", new { name, query = "C#", rules = new { excludeKeywords = exclude } });
        return (await Json(res)).GetProperty("id").GetInt32();
    }

    // Импорт и подтверждение карточек сбором: дальше тесты работают с уже оценёнными откликами
    private async Task<HttpResponseMessage> Import(string search, params object[] vacancies)
    {
        var response = await _api.PostAsJsonAsync("/api/import", new { search, vacancies });
        if (response.IsSuccessStatusCode)
            await factory.ConfirmImportedAsync();
        return response;
    }

    private static object Card(string id, string title, string description = "", int? salaryFrom = null) =>
        new { id, title, company = "Acme", description, salaryFrom, salaryCurrency = "RUR", workFormat = "Удалённо" };

    private Task<HttpResponseMessage> SetStatus(string id, string status, string? reason = null) =>
        _api.PostAsJsonAsync($"/api/vacancies/{id}/status", new { status, reason });

    // Расширение сверяет контракт API перед запуском очереди (#77)
    [Fact]
    public async Task Version_ReturnsBuildAndContract()
    {
        var version = await Json(await _api.GetAsync("/api/version"));

        Assert.Matches(@"^\d+\.\d+\.\d+(-rc\.\d+)?$", version.GetProperty("version").GetString()!);
        Assert.False(string.IsNullOrWhiteSpace(version.GetProperty("commit").GetString()));
        Assert.True(version.GetProperty("commit").GetString()!.Length <= 7);
        Assert.Equal(HhAutoApplier.Application.ApiContract.Version, version.GetProperty("apiVersion").GetInt32());
    }

    // Без входа (#116): по ответу deploy.sh сверяет выкатанный коммит
    [Fact]
    public async Task Version_WithoutLogin_ReturnsVersion()
    {
        var response = await factory.CreateClient().GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var version = await Json(response);
        Assert.Matches(@"^\d+\.\d+\.\d+(-rc\.\d+)?$", version.GetProperty("version").GetString()!);
        Assert.Equal(HhAutoApplier.Application.ApiContract.Version, version.GetProperty("apiVersion").GetInt32());
        // Боевой сервер без STAGE_LABEL (#124): метки нет
        Assert.Equal(JsonValueKind.Null, version.GetProperty("stage").ValueKind);
    }

    // CORS выключен по умолчанию (#20): чужой сайт не получает разрешения ни на preflight, ни на обычный запрос
    [Fact]
    public async Task Cors_ForeignOrigin_NotAllowedByDefault()
    {
        var client = factory.CreateClient();
        var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/stats");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        preflight.Headers.Add("Access-Control-Request-Headers", "X-Api-Key");
        Assert.False((await client.SendAsync(preflight)).Headers.Contains("Access-Control-Allow-Origin"));

        var simple = new HttpRequestMessage(HttpMethod.Get, "/health");
        simple.Headers.Add("Origin", "chrome-extension://abcdefghijklmnop");
        Assert.False((await client.SendAsync(simple)).Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task ApiKey_RequiredExceptHealth()
    {
        var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        // Документация API — только после входа (#174)
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/scalar/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateApiClient().GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateApiClient().GetAsync("/scalar/")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.GetAsync("/api/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateTokenClient().GetAsync("/api/stats")).StatusCode);
    }

    [Fact]
    public async Task Searches_CreateUpdateDelete()
    {
        var id = await SaveSearch();
        var updated = await Json(await _api.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "ASP.NET", area = "", extraParams = "&work_format=REMOTE" }));
        Assert.Equal(id, updated.GetProperty("id").GetInt32());
        Assert.Equal("ASP.NET", updated.GetProperty("query").GetString());
        Assert.Equal("work_format=REMOTE", updated.GetProperty("extraParams").GetString());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("area").ValueKind);

        Assert.Single((await Json(await _api.GetAsync("/api/searches"))).EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await _api.PutAsJsonAsync("/api/searches", new { name = "x", query = "" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _api.DeleteAsync($"/api/searches/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.DeleteAsync($"/api/searches/{id}")).StatusCode);
    }

    [Fact]
    public async Task Resumes_SeededAndUpdatedByName()
    {
        var seeded = await Json(await _api.GetAsync("/api/resumes"));
        Assert.Equal([".NET", "PHP"], seeded.EnumerateArray().Select(r => r.GetProperty("name").GetString()));

        var updated = await Json(await _api.PutAsJsonAsync("/api/resumes", new { name = ".NET", match = "C# .NET", keywords = new[] { "c#", " blazor ", "C#" } }));
        Assert.Equal(["c#", "blazor"], updated.GetProperty("keywords").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal(2, (await Json(await _api.GetAsync("/api/resumes"))).GetArrayLength());
    }

    [Fact]
    public async Task Import_EvaluatesRules_SkipsKnown_RejectsUnknownSearch()
    {
        await SaveSearch("dotnet", "junior");

        var first = await Json(await Import("dotnet",
            Card("1", "Senior C# разработчик", "ASP.NET, PostgreSQL", 300_000),
            Card("2", "Junior C# разработчик"),
            Card("3", "PHP разработчик", "Laravel")));
        // Ответ импорта — до подтверждения: все ждут; оценка — после него
        Assert.Equal((3, 3, 0, 0, 3), (first.GetProperty("received").GetInt32(), first.GetProperty("added").GetInt32(),
            first.GetProperty("queued").GetInt32(), first.GetProperty("skipped").GetInt32(), first.GetProperty("waiting").GetInt32()));
        Assert.Equal(2, (await Json(await _api.GetAsync("/api/vacancies?status=Queued"))).GetArrayLength());

        var again = await Json(await Import("dotnet", Card("1", "Senior C# разработчик")));
        Assert.Equal(0, again.GetProperty("added").GetInt32());

        var unknown = await Import("nope", Card("9", "x"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Contains("nope", await unknown.Content.ReadAsStringAsync());

        var skipped = await Json(await _api.GetAsync("/api/vacancies?status=Skipped"));
        Assert.Equal("стоп-слово «junior»", skipped[0].GetProperty("statusReason").GetString());
    }

    [Fact]
    public async Task Queue_BestFirst_WithResumeAndLimit()
    {
        await SaveSearch();
        await Json(await Import("dotnet",
            Card("1", "C# разработчик"),
            Card("2", "Senior C# .NET разработчик", "ASP.NET Core, PostgreSQL, Docker, Kafka", 300_000),
            Card("3", "PHP разработчик", "Laravel")));

        var queue = await Json(await _api.GetAsync("/api/queue"));
        var scores = queue.EnumerateArray().Select(v => v.GetProperty("score").GetInt32()).ToList();
        Assert.Equal(scores.OrderDescending(), scores);
        Assert.Equal("2", queue[0].GetProperty("id").GetString());
        Assert.Equal(".NET", queue[0].GetProperty("resumeProfile").GetString());

        Assert.Equal(["3"], (await Json(await _api.GetAsync("/api/queue?resume=PHP"))).EnumerateArray().Select(v => v.GetProperty("id").GetString()));
        Assert.Equal(1, (await Json(await _api.GetAsync("/api/queue?limit=1"))).GetArrayLength());
    }

    [Fact]
    public async Task Status_Transitions_AndErrors()
    {
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик")));

        var applied = await Json(await SetStatus("1", "Applied"));
        Assert.Equal("Applied", applied.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, applied.GetProperty("appliedAt").ValueKind);

        Assert.Equal(HttpStatusCode.Conflict, (await SetStatus("1", "Applied")).StatusCode);
        Assert.Equal("Rejected", (await Json(await SetStatus("1", "Rejected", "отказ"))).GetProperty("status").GetString());

        // История отклика переживает сохранение в jsonb: создан → в очереди → отклик → отказ
        var history = (await Json(await _api.GetAsync("/api/vacancies?status=Rejected"))).EnumerateArray().Single().GetProperty("history");
        Assert.Equal(["New", "Queued", "Applied", "Rejected"], history.EnumerateArray().Select(e => e.GetProperty("to").GetString()));
        Assert.Equal("отказ", history[3].GetProperty("reason").GetString());
        Assert.Equal("Applied", history[3].GetProperty("from").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await SetStatus("2", "Rejected")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SetStatus("2", "New")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetStatus("404", "Skipped")).StatusCode);

        await Json(await SetStatus("2", "Skipped", "анкета"));
        Assert.Equal(0, (await Json(await _api.GetAsync("/api/queue"))).GetArrayLength());
        await Json(await SetStatus("2", "Queued"));
        Assert.Equal(1, (await Json(await _api.GetAsync("/api/queue"))).GetArrayLength());

        var stats = await Json(await _api.GetAsync("/api/stats"));
        Assert.Equal((1, 1), (stats.GetProperty("Rejected").GetInt32(), stats.GetProperty("Queued").GetInt32()));
    }

    [Fact]
    public async Task Collect_AddsNew_DoesNotRefetchKnown_StopsWhenBlocked()
    {
        await SaveSearch("dotnet", "junior");
        factory.Source.Add("10", "C# разработчик", "ASP.NET Core");
        factory.Source.Add("11", "Junior C# разработчик", "");

        var first = await Json(await _api.PostAsync("/api/collect", null));
        Assert.Equal((2, 1, 1), (first.GetProperty("added").GetInt32(), first.GetProperty("queued").GetInt32(), first.GetProperty("skipped").GetInt32()));
        Assert.Equal(2, factory.Source.DetailsLoaded);

        var second = await Json(await _api.PostAsync("/api/collect", null));
        Assert.Equal(0, second.GetProperty("added").GetInt32());
        Assert.Equal(2, factory.Source.DetailsLoaded);

        factory.Source.Blocked = true;
        var blocked = await _api.PostAsync("/api/collect", null);
        Assert.Equal(HttpStatusCode.BadGateway, blocked.StatusCode);
        Assert.Contains("капча", await blocked.Content.ReadAsStringAsync());
    }

    // hh.ru показывает часть вакансий с задержкой: новая может лежать глубже страницы, где всё уже известно (#73)
    [Fact]
    public async Task Collect_FindsNewVacancyBehindPageOfKnownOnes()
    {
        await SaveSearch("dotnet", "junior");
        factory.Source.Add("10", "C# разработчик", "ASP.NET Core");
        Assert.Equal(1, (await Json(await _api.PostAsync("/api/collect", null))).GetProperty("added").GetInt32());

        factory.Source.Add("20", "Senior C# разработчик", "ASP.NET Core", page: 1);
        Assert.Equal(1, (await Json(await _api.PostAsync("/api/collect", null))).GetProperty("added").GetInt32());
    }

    // Число откликов (#148): при сборе — со страницы вакансии, потом не переписывается; при отклике — из отчёта расширения
    [Fact]
    public async Task Collect_SavesResponses_AndApplyReportSavesOwn()
    {
        await SaveSearch();
        factory.Source.Add("10", "C# разработчик", "ASP.NET Core");
        factory.Source.SearchResponses["10"] = 40;
        factory.Source.PageResponses["10"] = 55;
        await Json(await _api.PostAsync("/api/collect", null));

        // Повторный сбор встречает известную вакансию: число на момент первого сбора остаётся
        factory.Source.SearchResponses["10"] = 300;
        factory.Source.PageResponses["10"] = 310;
        await Json(await _api.PostAsync("/api/collect", null));

        var applied = await Json(await _api.PostAsJsonAsync("/api/vacancies/10/status", new { status = "Applied", responses = 120 }));
        Assert.Equal(55, applied.GetProperty("responsesAtCollect").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, applied.GetProperty("responsesAtCollectAt").ValueKind);
        Assert.Equal(120, applied.GetProperty("responsesAtApply").GetInt32());

        var lines = Encoding.UTF8.GetString((await (await _api.GetAsync("/api/report?format=csv")).Content.ReadAsByteArrayAsync())[3..]).Split("\r\n");
        Assert.EndsWith(";55;120", lines[1]);
    }

    // Прежний клиент не шлёт число, отрицательное — тоже «нет данных»
    [Fact]
    public async Task ApplyReport_WithoutResponses_LeavesNoData()
    {
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик")));

        var applied = await Json(await SetStatus("1", "Applied"));
        Assert.Equal(JsonValueKind.Null, applied.GetProperty("responsesAtApply").ValueKind);
        Assert.Equal(JsonValueKind.Null, applied.GetProperty("responsesAtCollect").ValueKind);

        var negative = await Json(await _api.PostAsJsonAsync("/api/vacancies/2/status", new { status = "Applied", responses = -1 }));
        Assert.Equal(JsonValueKind.Null, negative.GetProperty("responsesAtApply").ValueKind);
    }

    // Кнопка только запускает сбор, состояние читается отдельно (#74)
    [Fact]
    public async Task CollectStart_RunsInBackground_OneAtATime_AndReportsState()
    {
        await SaveSearch("dotnet", "junior");
        factory.Source.Add("30", "C# разработчик", "ASP.NET Core");
        var hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.Source.Hold = hold;

        var started = await Json(await _api.PostAsync("/api/collect/start", null));
        Assert.Equal("по кнопке", started.GetProperty("current").GetProperty("trigger").GetString());

        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsync("/api/collect/start", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsync("/api/collect", null)).StatusCode);

        hold.SetResult();
        var state = await CollectionFinished();
        var last = state.GetProperty("last");
        Assert.Equal(("по кнопке", 1, 1), (last.GetProperty("trigger").GetString(), last.GetProperty("seen").GetInt32(), last.GetProperty("added").GetInt32()));
        Assert.True(last.TryGetProperty("finishedAt", out _));

        // Запуск освободился
        Assert.Equal(HttpStatusCode.OK, (await _api.PostAsync("/api/collect/start", null)).StatusCode);
        await CollectionFinished();
    }

    private async Task<JsonElement> CollectionFinished()
    {
        for (var i = 0; i < 100; i++)
        {
            var state = await Json(await _api.GetAsync("/api/collect/status"));
            if (!state.TryGetProperty("current", out var current) || current.ValueKind == JsonValueKind.Null)
                return state;

            await Task.Delay(100);
        }

        throw new TimeoutException("Сбор не завершился");
    }

    [Fact]
    public async Task LlmCheck_WithoutKey_Is503_AndDoesNotCallProvider()
    {
        var res = await _api.PostAsync("/api/llm/check", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
        Assert.Contains("LLM_API_KEY", await res.Content.ReadAsStringAsync());
        Assert.Equal(0, factory.Llm.Calls);
    }

    [Fact]
    public async Task LlmEvaluate_PendingGoToQueueOrSkipped_StopsOnLimit()
    {
        factory.Llm.Configured = true;
        factory.Llm.Answers.Enqueue("""{"verdict": "fit", "score": 90, "resume": ".NET", "reason": "стек совпадает"}""");
        factory.Llm.Answers.Enqueue("""Думаю так: {"verdict": "reject", "score": 15, "resume": null, "reason": "1С"}""");
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# и 1С разработчик"), Card("3", "C# разработчик")));

        // С настроенной LLM прошедшие правила ждут оценки и в очередь расширения не попадают
        Assert.Equal(0, (await Json(await _api.GetAsync("/api/queue"))).GetArrayLength());

        var res = await Json(await _api.PostAsJsonAsync("/api/llm/evaluate", new { limit = 10 }));
        Assert.Equal((2, 1, 1, 1), (res.GetProperty("evaluated").GetInt32(), res.GetProperty("fit").GetInt32(),
            res.GetProperty("rejected").GetInt32(), res.GetProperty("remaining").GetInt32()));
        Assert.Contains("лимит", res.GetProperty("stoppedBy").GetString());

        var all = (await Json(await _api.GetAsync("/api/vacancies"))).EnumerateArray().ToDictionary(v => v.GetProperty("id").GetString()!);
        var v1 = all["1"];
        Assert.Equal(("Queued", "Fit", 90), (v1.GetProperty("status").GetString(), v1.GetProperty("llmVerdict").GetString(), v1.GetProperty("score").GetInt32()));
        var v2 = all["2"];
        Assert.Equal(("Skipped", "LLM: 1С"), (v2.GetProperty("status").GetString(), v2.GetProperty("statusReason").GetString()));
        Assert.Equal("Pending", all["3"].GetProperty("status").GetString());

        // Журнал: два ответа и одна неудача из-за лимита
        var calls = await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls.Select(c => c.Error == null).ToList()));
        Assert.Equal([true, true, false], calls);
    }

    // #113: пауза LLM или дневной лимит — запрос не ушёл, в журнал не пишется (раньше — строка с промптом каждую минуту)
    [Fact]
    public async Task LlmEvaluate_RefusedBeforeSend_NotLogged()
    {
        factory.Llm.Configured = true;
        factory.Llm.UnsentWhenEmpty = true;
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик")));

        var res = await Json(await _api.PostAsJsonAsync("/api/llm/evaluate", new { limit = 10 }));
        Assert.Contains("лимит", res.GetProperty("stoppedBy").GetString());
        Assert.Equal(1, res.GetProperty("remaining").GetInt32());

        Assert.Equal(0, await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls.Count())));
    }

    // #113: журнал LlmCalls хранится 90 дней
    [Fact]
    public async Task PurgeLlmCalls_RemovesOlderThanRetention()
    {
        var now = DateTimeOffset.UtcNow;
        await factory.WithDbAsync(db =>
        {
            db.LlmCalls.Add(HhAutoApplier.Domain.Llm.LlmCall.Succeeded("old", null, "m", "p", "r", 1, 1, now.AddDays(-91)));
            db.LlmCalls.Add(HhAutoApplier.Domain.Llm.LlmCall.Succeeded("recent", null, "m", "p", "r", 1, 1, now.AddDays(-89)));
            return db.SaveChangesAsync();
        });

        var purged = await factory.WithDbAsync(db =>
            new HhAutoApplier.Application.Commands.Llm.PurgeLlmCallsCommandHandler(db, TimeProvider.System).Handle(new()));

        Assert.Equal(1, purged);
        Assert.Equal(["recent"], await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls.Select(c => c.Purpose).ToList())));
    }

    [Fact]
    public async Task LlmLetters_ForQueuedWithoutLetter_ByResumeTemplate()
    {
        await SaveSearch();
        await Json(await _api.PutAsJsonAsync("/api/resumes", new { name = ".NET", match = "C# .NET", keywords = new[] { "c#" }, letterTemplate = "С уважением, Иван" }));
        // Без LLM на импорте вакансии сразу в очереди
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик"), Card("3", "C# разработчик")));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _api.PostAsJsonAsync("/api/llm/letters", new { })).StatusCode);

        factory.Llm.Configured = true;
        const string letter = "Здравствуйте! Пишу на C#, ASP.NET Core знаю хорошо.\n\nС уважением, Иван";
        factory.Llm.Answers.Enqueue(letter);
        factory.Llm.Answers.Enqueue("Не могу.");
        var res = await Json(await _api.PostAsJsonAsync("/api/llm/letters", new { limit = 10 }));
        Assert.Equal((1, 1, 2), (res.GetProperty("written").GetInt32(), res.GetProperty("failed").GetInt32(), res.GetProperty("remaining").GetInt32()));
        Assert.Contains("лимит", res.GetProperty("stoppedBy").GetString());

        // Письмо уходит в расширение вместе с очередью
        var letters = (await Json(await _api.GetAsync("/api/queue"))).EnumerateArray()
            .Select(v => v.GetProperty("coverLetter")).Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()).ToList();
        Assert.Equal([letter], letters);

        var prompts = await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls.Where(c => c.Purpose == "cover-letter").Select(c => c.Prompt).ToList()));
        Assert.Equal(3, prompts.Count);
        Assert.All(prompts, p => Assert.Contains("С уважением, Иван", p));

        // Сброс и повтор: письмо очереди пишется заново
        var reset = await Json(await _api.PostAsJsonAsync("/api/llm/letters/reset", new { }));
        Assert.Equal(1, reset.GetProperty("reset").GetInt32());
        factory.Llm.Answers.Enqueue("Здравствуйте! Переписанное письмо под вакансию, без выдуманных фактов.\n\nС уважением, Иван");
        factory.Llm.Answers.Enqueue("Здравствуйте! Второе письмо под вакансию, без выдуманных фактов.\n\nС уважением, Иван");
        factory.Llm.Answers.Enqueue("Здравствуйте! Третье письмо под вакансию, без выдуманных фактов.\n\nС уважением, Иван");
        var rewritten = await Json(await _api.PostAsJsonAsync("/api/llm/letters", new { limit = 10 }));
        Assert.Equal((3, 0), (rewritten.GetProperty("written").GetInt32(), rewritten.GetProperty("remaining").GetInt32()));
        var all = (await Json(await _api.GetAsync("/api/queue"))).EnumerateArray().Select(v => v.GetProperty("coverLetter").GetString()).ToList();
        Assert.DoesNotContain(letter, all);
        Assert.Equal(0, (await Json(await _api.PostAsJsonAsync("/api/llm/letters/reset", new { vacancyIds = new[] { "404" } }))).GetProperty("reset").GetInt32());
    }

    // Цифры письма — только из фактов: одна исправленная попытка, иначе письма нет и вакансия сутки не переписывается
    [Fact]
    public async Task CoverLetters_FiguresNotFromFacts_RetryOnceThenGiveUp()
    {
        await SaveSearch();
        await Json(await _api.PutAsJsonAsync("/api/resumes", new { name = ".NET", match = "C#", keywords = new[] { "c#" }, summary = "Снизил нагрузку на БД на 30–40%" }));
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик")));
        factory.Llm.Configured = true;

        const string bad = "Здравствуйте! Снизил нагрузку на базу данных до 30 %, буду рад работать у вас.";
        const string good = "Здравствуйте! Снизил нагрузку на базу данных на 30–40%, похожие задачи есть и у вас.";
        factory.Llm.Answers.Enqueue(bad);
        factory.Llm.Answers.Enqueue(good);
        factory.Llm.Answers.Enqueue(bad);
        factory.Llm.Answers.Enqueue(bad);
        var res = await Json(await _api.PostAsJsonAsync("/api/llm/letters", new { limit = 10 }));
        Assert.Equal((1, 1), (res.GetProperty("written").GetInt32(), res.GetProperty("failed").GetInt32()));
        Assert.Equal(4, factory.Llm.Calls);

        // Повтор — с письмом модели и списком неверных цифр
        var retry = factory.Llm.Requests[1].Messages;
        Assert.Equal("assistant", retry[^2].Role);
        Assert.Contains("30", retry[^1].Content);

        var letters = (await Json(await _api.GetAsync("/api/queue"))).EnumerateArray()
            .Select(v => v.GetProperty("coverLetter")).Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()).ToList();
        Assert.Equal([good], letters);
        var errors = await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls.Where(c => c.Error != null).Select(c => c.Error!).ToList()));
        Assert.Equal(3, errors.Count);
        Assert.All(errors, e => Assert.StartsWith(CoverLetterWriting.FiguresError, e));

        // Вторая вакансия сутки не переписывается: запросов к LLM нет
        await Json(await _api.PostAsJsonAsync("/api/llm/letters", new { limit = 10 }));
        Assert.Equal(4, factory.Llm.Calls);
    }

    [Fact]
    public async Task Questionnaire_FromExtension_AnsweredByLlm_BackToQueue()
    {
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик")));

        // Расширение встретило анкеты: вакансии уходят из очереди ждать ответов
        object Questions(string option) => new
        {
            questions = new object[]
            {
                new { question = "Какой принцип SOLID про абстракции?", type = "Radio", options = new[] { "SRP", option } },
                new { question = "Зарплатные ожидания?", type = "Text" },
            },
        };
        var submitted = await Json(await _api.PostAsJsonAsync("/api/vacancies/1/questionnaire", Questions("DIP")));
        Assert.Equal("Questionnaire", submitted.GetProperty("status").GetString());
        await Json(await _api.PostAsJsonAsync("/api/vacancies/2/questionnaire", Questions("DIP")));
        Assert.Equal(HttpStatusCode.NotFound, (await _api.PostAsJsonAsync("/api/vacancies/404/questionnaire", Questions("DIP"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _api.PostAsJsonAsync("/api/vacancies/1/questionnaire", new { questions = Array.Empty<object>() })).StatusCode);
        Assert.Equal(0, (await Json(await _api.GetAsync("/api/queue"))).GetArrayLength());

        // Порядок — по баллу, у обеих он одинаковый: подходящий ответ годится для любой, неподходящий вариант — пропуск.
        // Текстовый ответ без цифр — на ручную проверку (#58)
        factory.Llm.Configured = true;
        factory.Llm.Answers.Enqueue("""{"answers": ["dip", "готов обсудить"]}""");
        factory.Llm.Answers.Enqueue("""{"answers": ["LSP", "готов обсудить"]}""");
        var res = await Json(await _api.PostAsJsonAsync("/api/llm/answers", new { limit = 10 }));
        Assert.Equal((1, 1, 0), (res.GetProperty("answered").GetInt32(), res.GetProperty("failed").GetInt32(), res.GetProperty("remaining").GetInt32()));

        Assert.Equal(0, (await Json(await _api.GetAsync("/api/queue"))).GetArrayLength());
        var review = Assert.Single((await Json(await _api.GetAsync("/api/vacancies?status=Review"))).EnumerateArray());
        Assert.Equal("анкета: проверить ответы LLM", review.GetProperty("statusReason").GetString());
        var answers = review.GetProperty("questions").EnumerateArray()
            .Select(q => (q.GetProperty("type").GetString(), q.GetProperty("answer")[0].GetString())).ToList();
        Assert.Equal([("Radio", "DIP"), ("Text", "готов обсудить")], answers);

        var skipped = Assert.Single((await Json(await _api.GetAsync("/api/vacancies?status=Skipped"))).EnumerateArray());
        Assert.Contains("LSP", skipped.GetProperty("statusReason").GetString());

        // Человек поправил текстовый ответ и одобрил — в очередь с его ответом; ответы не по числу вопросов — 409
        var id = review.GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsJsonAsync($"/api/vacancies/{id}/review",
            new { approve = true, answers = new[] { new[] { "DIP" } } })).StatusCode);
        // #115: выбор — только из вариантов вопроса, у Radio — ровно один
        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsJsonAsync($"/api/vacancies/{id}/review",
            new { approve = true, answers = new[] { new[] { "OCP" }, new[] { "от 250 000 ₽" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsJsonAsync($"/api/vacancies/{id}/review",
            new { approve = true, answers = new[] { Array.Empty<string>(), new[] { "от 250 000 ₽" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsJsonAsync($"/api/vacancies/{id}/review",
            new { approve = true, answers = new[] { new[] { "SRP", "DIP" }, new[] { "от 250 000 ₽" } } })).StatusCode);
        var approved = await Json(await _api.PostAsJsonAsync($"/api/vacancies/{id}/review",
            new { approve = true, answers = new[] { new[] { "srp" }, new[] { "от 250 000 ₽" } } }));
        Assert.Equal("Queued", approved.GetProperty("status").GetString());
        var queued = Assert.Single((await Json(await _api.GetAsync("/api/queue"))).EnumerateArray());
        Assert.Equal("от 250 000 ₽", queued.GetProperty("questions")[1].GetProperty("answer")[0].GetString());
        // Вариант сохраняется так, как написан в анкете
        Assert.Equal("SRP", queued.GetProperty("questions")[0].GetProperty("answer")[0].GetString());
    }

    // #58: цифры текстовых ответов — только из резюме и профиля, зарплата — только в ответе о ней и только из пожеланий;
    // нарушение — одна исправленная попытка, потом на проверку даже у поиска «без проверки». Поиск «без проверки» — сразу в очередь
    [Fact]
    public async Task Questionnaire_FiguresNotFromFacts_RetryThenReview_TrustedSearchToQueue()
    {
        await Json(await _api.PutAsJsonAsync("/api/searches", new { name = "trusted", query = "C#", rules = new { skipReview = true, minSalaryRub = 250_000 } }));
        await Json(await Import("trusted", Card("1", "C# разработчик"), Card("2", "C# разработчик")));
        object Questions() => new { questions = new object[] { new { question = "Зарплатные ожидания?", type = "Text" }, new { question = "Сколько лет на C#?", type = "Text" } } };
        factory.Llm.Configured = true;

        await Json(await _api.PostAsJsonAsync("/api/vacancies/1/questionnaire", Questions()));
        factory.Llm.Answers.Enqueue("""{"answers": ["от 250 000 ₽", "расскажу на собеседовании"]}""");
        await Json(await _api.PostAsJsonAsync("/api/llm/answers", new { limit = 10 }));
        // Вторая ещё в очереди без анкеты
        Assert.Equal(["1", "2"], (await Json(await _api.GetAsync("/api/queue"))).EnumerateArray().Select(q => q.GetProperty("id").GetString()).Order());

        await Json(await _api.PostAsJsonAsync("/api/vacancies/2/questionnaire", Questions()));
        factory.Llm.Answers.Enqueue("""{"answers": ["от 300 000 ₽", "10 лет"]}""");
        factory.Llm.Answers.Enqueue("""{"answers": ["от 250 000 ₽", "10 лет"]}""");
        var res = await Json(await _api.PostAsJsonAsync("/api/llm/answers", new { limit = 10 }));
        Assert.Equal((1, 0), (res.GetProperty("answered").GetInt32(), res.GetProperty("remaining").GetInt32()));

        // Повтор — с ответом модели и списком неверных цифр
        var retry = factory.Llm.Requests[^1].Messages;
        Assert.Equal("assistant", retry[^2].Role);
        Assert.Contains("ответ 1: 300000", retry[^1].Content);

        var v = Assert.Single((await Json(await _api.GetAsync("/api/vacancies?status=Review"))).EnumerateArray());
        Assert.Equal(("2", "анкета: проверить — ответ 2: 10"), (v.GetProperty("id").GetString(), v.GetProperty("statusReason").GetString()));
        var errors = await factory.WithDbAsync(db => Task.FromResult(db.LlmCalls
            .Where(c => c.Purpose == QuestionnaireAnswering.Purpose && c.Error != null).Select(c => c.Error!).ToList()));
        Assert.Equal(["цифры не из фактов: ответ 1: 300000; ответ 2: 10", "цифры не из фактов: ответ 2: 10"], errors.Order());
    }

    [Fact]
    public async Task Review_DoubtfulWaitForHuman_ApproveWithLetterOrDecline()
    {
        factory.Llm.Configured = true;
        await SaveSearch();
        await Json(await _api.PutAsJsonAsync("/api/searches", new { name = "trusted", query = "C#", rules = new { skipReview = true } }));
        await Json(await Import("dotnet", Card("1", "C# разработчик"), Card("2", "C# разработчик")));
        await Json(await Import("trusted", Card("3", "C# разработчик")));
        for (var i = 0; i < 3; i++)
            factory.Llm.Answers.Enqueue("""{"verdict": "doubtful", "score": 55, "resume": ".NET", "reason": "мало опыта"}""");
        await Json(await _api.PostAsJsonAsync("/api/llm/evaluate", new { limit = 10 }));

        // Сомнительные ждут человека; поиск «без проверки» — сразу в очередь
        Assert.Equal(["3"], (await Json(await _api.GetAsync("/api/queue"))).EnumerateArray().Select(v => v.GetProperty("id").GetString()));
        var review = (await Json(await _api.GetAsync("/api/vacancies?status=Review"))).EnumerateArray().Select(v => v.GetProperty("id").GetString()).Order();
        Assert.Equal(["1", "2"], review);

        var approved = await Json(await _api.PostAsJsonAsync("/api/vacancies/1/review", new { approve = true, coverLetter = "Моё письмо" }));
        Assert.Equal(("Queued", "Моё письмо", "manual"), (approved.GetProperty("status").GetString(),
            approved.GetProperty("coverLetter").GetString(), approved.GetProperty("coverLetterModel").GetString()));
        var declined = await Json(await _api.PostAsJsonAsync("/api/vacancies/2/review", new { approve = false, reason = "не мой стек" }));
        Assert.Equal(("Skipped", "отклонено вручную: не мой стек"), (declined.GetProperty("status").GetString(), declined.GetProperty("statusReason").GetString()));

        Assert.Equal(HttpStatusCode.Conflict, (await _api.PostAsJsonAsync("/api/vacancies/2/review", new { approve = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.PostAsJsonAsync("/api/vacancies/404/review", new { approve = true })).StatusCode);
    }

    [Fact]
    public async Task OldPages_RedirectToWebInterface()
    {
        var page = await factory.CreateClient().GetAsync("/review.html");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("url=/review", await page.Content.ReadAsStringAsync());
        Assert.Contains("url=/dialogs", await (await factory.CreateClient().GetAsync("/dialogs.html")).Content.ReadAsStringAsync());
    }

    // Сборка веба (#130, npm run build:web) — в wwwroot: без неё страницы нет, и тесты ниже падают
    [Fact]
    public async Task WebInterface_AtRoot_WithoutKey()
    {
        var client = factory.CreateClient();
        var page = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("no-cache", page.Headers.CacheControl?.ToString());
        var html = await page.Content.ReadAsStringAsync();

        // Скрипт и стили — с отпечатком в имени: новая сборка — новые имена, их можно кэшировать надолго
        var script = System.Text.RegularExpressions.Regex.Match(html, "<script type=\"module\" src=\"(/app\\.[A-Z0-9]{8}\\.js)\"").Groups[1].Value;
        var styles = System.Text.RegularExpressions.Regex.Match(html, "<link rel=\"stylesheet\" href=\"(/app\\.[A-Z0-9]{8}\\.css)\"").Groups[1].Value;
        Assert.NotEmpty(script);
        Assert.NotEmpty(styles);
        foreach (var file in new[] { script, styles })
        {
            var response = await client.GetAsync(file);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("immutable", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task WebInterface_PwaAssets_ArePublicAndRevalidated()
    {
        var client = factory.CreateClient();
        var page = await client.GetStringAsync("/review");
        Assert.Contains("<link rel=\"manifest\" href=\"/manifest.webmanifest\">", page);

        var manifest = await client.GetAsync("/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifest.StatusCode);
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", manifest.Headers.CacheControl?.ToString());
        using var json = JsonDocument.Parse(await manifest.Content.ReadAsStringAsync());
        Assert.Equal("/", json.RootElement.GetProperty("id").GetString());
        Assert.Equal("/", json.RootElement.GetProperty("scope").GetString());
        Assert.Equal("standalone", json.RootElement.GetProperty("display").GetString());
        foreach (var icon in json.RootElement.GetProperty("icons").EnumerateArray())
        {
            var response = await client.GetAsync(icon.GetProperty("src").GetString());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        }

        // Значки уведомления (#159): push-events.js ссылается на них
        var pushEvents = await client.GetStringAsync("/push-events.js");
        foreach (var path in new[] { "/pwa/app-192.png", "/pwa/badge-96.png" })
        {
            Assert.Contains(path, pushEvents);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
        }

        var worker = await client.GetAsync("/service-worker.js");
        Assert.Equal(HttpStatusCode.OK, worker.StatusCode);
        Assert.Contains("javascript", worker.Content.Headers.ContentType?.MediaType ?? "");
        Assert.Equal("no-cache", worker.Headers.CacheControl?.ToString());
    }

    // Разделы — на путях (#130): обновление страницы на разделе отдаёт ту же страницу, а неизвестный путь API остаётся 404
    [Theory]
    [InlineData("/vacancies")]
    [InlineData("/vacancies?status=Queued")]
    [InlineData("/kit/frame")]
    [InlineData("/review")]
    public async Task WebInterface_SectionPath_ServesPage(string path)
    {
        var page = await factory.CreateClient().GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("<script type=\"module\"", await page.Content.ReadAsStringAsync());
    }

    // Прежний интерфейс (#248): /ui/old ставит cookie, и те же адреса отдают прежнюю страницу; /ui/new возвращает новую
    [Fact]
    public async Task OldInterface_IsChosenByCookie_AndReturnsToTheSameSection()
    {
        const string old = "src=\"/old/app.";
        var client = factory.CreateClient();
        Assert.DoesNotContain(old, await client.GetStringAsync("/"));

        client.DefaultRequestHeaders.Referrer = new Uri(client.BaseAddress!, "/vacancies?status=Queued");
        var page = await client.GetAsync("/ui/old");
        Assert.Equal("/vacancies?status=Queued", page.RequestMessage!.RequestUri!.PathAndQuery);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains(old, html);
        Assert.Contains(old, await client.GetStringAsync("/"));
        Assert.Contains(old, await client.GetStringAsync("/review"));
        foreach (System.Text.RegularExpressions.Match file in System.Text.RegularExpressions.Regex.Matches(html, "(?:src|href)=\"(/[^\"]+)\""))
            if (Path.HasExtension(file.Groups[1].Value))
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(file.Groups[1].Value)).StatusCode);

        Assert.DoesNotContain(old, await client.GetStringAsync("/ui/new"));
        Assert.DoesNotContain(old, await client.GetStringAsync("/review"));

        // Чужой адрес возврата не принимается
        client.DefaultRequestHeaders.Referrer = new Uri("https://example.com/evil");
        Assert.Equal("/", (await client.GetAsync("/ui/new")).RequestMessage!.RequestUri!.PathAndQuery);
    }

    [Theory]
    [InlineData("/api/неизвестное")]
    [InlineData("/api")]
    [InlineData("/API/unknown")]
    [InlineData("/health/x")]
    [InlineData("/app.00000000.js")]
    public async Task WebInterface_ServerPathsAndFiles_NotPage(string path)
    {
        var response = await factory.CreateClient().GetAsync(path);
        Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized, $"{path}: {response.StatusCode}");
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Report_JsonAndCsv()
    {
        await SaveSearch();
        await Json(await Import("dotnet", Card("1", "C# разработчик", "", 250_000), Card("2", "C# разработчик")));
        await Json(await SetStatus("1", "Applied"));

        Assert.Equal(["1"], (await Json(await _api.GetAsync("/api/report"))).EnumerateArray().Select(v => v.GetProperty("id").GetString()));

        var csv = await _api.GetAsync("/api/report?format=csv");
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var bytes = await csv.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n");
        Assert.Equal("Вакансия;Стек;Компания;Оплата;Формат;Ссылка;Дата;Резюме;Статус;Откликов при сборе;Откликов при отклике", lines[0]);
        Assert.Contains("\"от 250000 RUR\"", lines[1]);
        Assert.EndsWith(";\"отклик отправлен\";;", lines[1]);
        Assert.Equal(2, lines.Length);
    }

    // Название и компания — от работодателя: формула в CSV не должна исполниться в Excel
    [Theory]
    [InlineData("=HYPERLINK(\"http://evil\")", "\"'=HYPERLINK(\"\"http://evil\"\")\"")]
    [InlineData("+7 разработчик C#", "\"'+7 разработчик C#\"")]
    [InlineData("-1 разработчик C#", "\"'-1 разработчик C#\"")]
    [InlineData("@SUM разработчик C#", "\"'@SUM разработчик C#\"")]
    [InlineData("C# = разработчик", "\"C# = разработчик\"")]
    public async Task Report_Csv_NeutralizesFormulas(string title, string cell)
    {
        await SaveSearch();
        var card = new { id = "1", title, company = "@Acme", description = "", salaryCurrency = "RUR", workFormat = "Удалённо" };
        await Json(await Import("dotnet", card));
        await Json(await SetStatus("1", "Applied"));

        var bytes = await (await _api.GetAsync("/api/report?format=csv")).Content.ReadAsByteArrayAsync();
        var cells = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n")[1];

        Assert.StartsWith(cell + ";", cells);
        Assert.Contains(";\"'@Acme\";", cells);
    }

    // Не прошедший оценку отклик клиент не отметит отправленным
    [Fact]
    public async Task SetStatus_AppliedBeforeEvaluation_Conflict()
    {
        await SaveSearch();
        factory.Llm.Configured = true;
        await Json(await Import("dotnet", Card("1", "C# разработчик")));

        Assert.Equal(HttpStatusCode.Conflict, (await SetStatus("1", "Applied")).StatusCode);

        var vacancy = (await Json(await _api.GetAsync("/api/vacancies"))).EnumerateArray().Single();
        Assert.Equal("Pending", vacancy.GetProperty("status").GetString());
    }
}
