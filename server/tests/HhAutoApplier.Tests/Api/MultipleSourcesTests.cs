using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// Несколько сайтов вакансий (#32): каждый поиск идёт на свои сайты, вакансию проверяет её сайт, расширение получает только hh.ru
[Collection(ApiCollection.Name)]
public class MultipleSourcesTests(ApiFactory factory) : IAsyncLifetime
{
    private const string HabrId = "habr-1";

    private readonly HttpClient _api = factory.CreateApiClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<string[]> SaveSearch(string[]? sources) =>
        (await Json(await _api.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#", rules = new { }, sources })))
        .GetProperty("sources").EnumerateArray().Select(s => s.GetString()!).ToArray();

    private async Task Collect() => await Json(await _api.PostAsync("/api/collect", null));

    private async Task<Dictionary<string, JsonElement>> Vacancies() =>
        (await Json(await _api.GetAsync("/api/vacancies?take=200"))).EnumerateArray().ToDictionary(v => v.GetProperty("id").GetString()!);

    // Одинаковый номер на двух сайтах: 1 и habr-1
    private async Task CollectBoth()
    {
        factory.Source.Add("1", "C# разработчик", "ASP.NET Core на hh");
        factory.Habr.Add(HabrId, "C# инженер", "ASP.NET Core на Хабре");
        await SaveSearch(["hh", "habr"]);
        await Collect();
    }

    [Fact]
    public async Task Search_DefaultsToHh_OldClientKeepsChoice_UnknownAndEmptyRejected()
    {
        Assert.Equal(["hh"], await SaveSearch(null));
        await Collect();
        Assert.Equal((1, 0), (factory.Source.Searches, factory.Habr.Searches));

        Assert.Equal(["hh", "habr"], await SaveSearch(["hh", "Habr", "hh"]));
        Assert.Equal(["hh", "habr"], await SaveSearch(null));

        foreach (var wrong in new string[][] { [], ["nope"] })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await _api.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#", sources = wrong })).StatusCode);
    }

    [Fact]
    public async Task SameNumberOnTwoSites_TwoVacancies_WithOwnLinks()
    {
        await CollectBoth();

        var all = await Vacancies();
        Assert.Equal(("hh", "https://hh.ru/vacancy/1"), (all["1"].GetProperty("source").GetString(), all["1"].GetProperty("url").GetString()));
        Assert.Equal(("habr", "https://career.habr.com/vacancies/1"),
            (all[HabrId].GetProperty("source").GetString(), all[HabrId].GetProperty("url").GetString()));
    }

    [Fact]
    public async Task Queue_GivesExtensionOnlyHh()
    {
        await CollectBoth();
        Assert.All((await Vacancies()).Values, v => Assert.Equal("Queued", v.GetProperty("status").GetString()));

        var queue = await Json(await _api.GetAsync("/api/queue"));

        Assert.Equal(["1"], queue.EnumerateArray().Select(v => v.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task List_And_Stats_SplitManualFromExtension()
    {
        await CollectBoth();
        async Task<string?[]> Ids(string query) =>
            (await Json(await _api.GetAsync($"/api/vacancies?{query}"))).EnumerateArray().Select(v => v.GetProperty("id").GetString()).Order().ToArray();

        Assert.Equal([HabrId], await Ids("status=Queued&manual=true"));
        Assert.Equal(["1"], await Ids("status=Queued&manual=false"));
        Assert.Equal([HabrId], await Ids("source=habr"));
        Assert.Equal(["1", HabrId], await Ids("status=Queued"));
        Assert.Equal(1, (await Json(await _api.GetAsync("/api/stats?manual=true"))).GetProperty("Queued").GetInt32());
        Assert.Equal(2, (await Json(await _api.GetAsync("/api/stats"))).GetProperty("Queued").GetInt32());
    }

    [Fact]
    public async Task ManualApply_MarksHabrVacancyApplied()
    {
        await CollectBoth();

        await Json(await _api.PostAsJsonAsync($"/api/vacancies/{HabrId}/status", new { status = "Applied" }));

        Assert.Equal("Applied", (await Vacancies())[HabrId].GetProperty("status").GetString());
    }

    [Fact]
    public async Task ArchiveCheck_AsksOnlyOwnSite()
    {
        await CollectBoth();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""UPDATE "Vacancies" SET "LastSeenAt" = now() - interval '25 hours'"""));
        await SaveSearch(["hh"]);
        factory.Source.Reset();
        factory.Source.AddUnlisted("1", "C# разработчик", "ASP.NET Core на hh");
        factory.Habr.ArchivedPages.Add(HabrId);
        factory.Habr.ResetCounters();

        await Collect();

        Assert.Equal((1, 1), (factory.Source.DetailsLoaded, factory.Habr.DetailsLoaded));
        var all = await Vacancies();
        Assert.Equal("Queued", all["1"].GetProperty("status").GetString());
        Assert.True(all[HabrId].GetProperty("vacancyArchived").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneSiteBlocked_OtherCollected_BlockReported(bool hhBlocked)
    {
        (hhBlocked ? factory.Source : factory.Habr).Blocked = true;
        factory.Source.Add("1", "C# разработчик", "ASP.NET Core на hh");
        factory.Habr.Add(HabrId, "C# инженер", "ASP.NET Core на Хабре");
        await SaveSearch(["hh", "habr"]);

        var response = await _api.PostAsync("/api/collect", null);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains(hhBlocked ? "fake:" : "fake-habr:", await response.Content.ReadAsStringAsync());
        Assert.Equal([hhBlocked ? HabrId : "1"], (await Vacancies()).Keys);
    }

    [Fact]
    public async Task BlockedOnArchiveCheck_OtherSiteStillChecked()
    {
        await CollectBoth();
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""UPDATE "Vacancies" SET "LastSeenAt" = now() - interval '25 hours'"""));
        await _api.DeleteAsync($"/api/searches/{(await Json(await _api.GetAsync("/api/searches")))[0].GetProperty("id").GetInt32()}");
        factory.Source.BlockedDetails.Add("1");
        factory.Habr.ArchivedPages.Add(HabrId);

        Assert.Equal(HttpStatusCode.BadGateway, (await _api.PostAsync("/api/collect", null)).StatusCode);

        var all = await Vacancies();
        Assert.Equal("Queued", all["1"].GetProperty("status").GetString());
        Assert.True(all[HabrId].GetProperty("vacancyArchived").GetBoolean());
    }

    private async Task SetCompany(string id, string company) =>
        await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync($"""UPDATE "Vacancies" SET "Company" = {company} WHERE "Id" = {id}"""));

    private async Task<string?[]> Statuses()
    {
        var all = await Vacancies();
        return [all["1"].GetProperty("status").GetString(), all[HabrId].GetProperty("status").GetString()];
    }

    // Одна вакансия на двух сайтах: остаётся hh.ru; возвращённую человеком сбор больше не убирает
    [Fact]
    public async Task SameVacancyOnBothSites_HabrSkipped_UntilRequeued()
    {
        factory.Source.Add("1", "Разработчик C#/.NET", "Текст hh");
        factory.Habr.Add(HabrId, "C# / .NET разработчик", "Другой текст");
        await SaveSearch(["hh", "habr"]);
        await Collect();
        await SetCompany("1", "ООО «Ромашка»");
        await SetCompany(HabrId, "Ромашка");

        await Collect();

        Assert.Equal(["Queued", "Skipped"], await Statuses());
        Assert.Contains("есть на hh.ru: 1", (await Vacancies())[HabrId].GetProperty("statusReason").GetString());

        await Json(await _api.PostAsJsonAsync($"/api/vacancies/{HabrId}/status", new { status = "Queued" }));
        await Collect();
        Assert.Equal(["Queued", "Queued"], await Statuses());
    }

    [Fact]
    public async Task AppliedOnHabr_HhTwinLeavesQueue_OtherCompanyStays()
    {
        factory.Source.Add("1", "C# разработчик", "Текст hh");
        factory.Source.Add("2", "C# разработчик", "Текст другой компании");
        factory.Habr.Add(HabrId, "C# разработчик", "Другой текст");
        await SaveSearch(["hh", "habr"]);
        await Collect();
        await SetCompany("1", "Ромашка");
        await SetCompany("2", "Лютик");
        await SetCompany(HabrId, "Ромашка");
        await Json(await _api.PostAsJsonAsync($"/api/vacancies/{HabrId}/status", new { status = "Applied" }));

        await Collect();

        Assert.Equal(["Skipped", "Applied"], await Statuses());
        Assert.Equal("Queued", (await Vacancies())["2"].GetProperty("status").GetString());
    }

    // Тот же удалённый текст на обоих сайтах, Хабр собран первым: он не закрывает собой отклик, который отправит расширение
    [Fact]
    public async Task RegionalGroups_DoNotMixSites()
    {
        const string text = "ASP.NET Core, PostgreSQL";
        factory.Source.Add("1", "C# разработчик", text);
        factory.Source.RegionalCards["1"] = ("Москва", "Удалённо");
        factory.Habr.Add(HabrId, "C# разработчик", text);
        factory.Habr.RegionalCards[HabrId] = ("Казань", "Удалённо");
        await SaveSearch(["habr"]);
        await Collect();
        await SaveSearch(["hh"]);

        await Collect();

        Assert.Equal(["Queued", "Skipped"], await Statuses());
        Assert.Contains("есть на hh.ru: 1", (await Vacancies())[HabrId].GetProperty("statusReason").GetString());
    }

    [Fact]
    public async Task Dashboard_SplitsBySite()
    {
        await CollectBoth();

        var habr = await Json(await _api.GetAsync("/api/dashboard?period=30&source=habr"));

        Assert.Equal(["habr", "hh"], habr.GetProperty("sources").EnumerateArray().Select(s => s.GetProperty("source").GetString()).Order());
        Assert.Equal("habr", habr.GetProperty("source").GetString());
    }
}
