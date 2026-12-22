using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HhAutoApplier.Tests.Api;

// Владельцы данных (#9): поиски, резюме и отклики у каждого пользователя свои, вакансия — общая
[Collection(ApiCollection.Name)]
public class OwnershipTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Password = "user-password-1";

    private readonly HttpClient _admin = factory.CreateApiClient();

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    // Пользователь создан администратором; клиент войдёт по паролю при первом запросе
    private async Task<(string Id, HttpClient Client)> CreateUser(string email)
    {
        var user = await Json(await _admin.PostAsJsonAsync("/api/users", new { email, password = Password, role = "User" }));
        return (user.GetProperty("id").GetString()!, factory.CreateLoggedInClient(email, Password));
    }

    private static async Task SaveSearch(HttpClient client, string name, string query = "C#", params string[] exclude) =>
        await Json(await client.PutAsJsonAsync("/api/searches", new { name, query, rules = new { excludeKeywords = exclude } }));

    private async Task Import(HttpClient client, string search, params string[] ids)
    {
        await Json(await client.PostAsJsonAsync("/api/import", new
        {
            search,
            vacancies = ids.Select(id => new { id, title = "C# разработчик", company = "Acme", description = "ASP.NET Core" }),
        }));
        await factory.ConfirmImportedAsync();
    }

    private static async Task<List<string?>> Names(HttpClient client, string url) =>
        (await Json(await client.GetAsync(url))).EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToList();

    private static async Task<List<JsonElement>> Vacancies(HttpClient client, string url = "/api/vacancies") =>
        (await Json(await client.GetAsync(url))).EnumerateArray().ToList();

    [Fact]
    public async Task TwoUsers_SameSearchName_DoNotSeeEachOther()
    {
        var (_, a) = await CreateUser("a@test.local");
        var (_, b) = await CreateUser("b@test.local");

        // Имя поиска уникально только в пределах пользователя
        await SaveSearch(a, "dotnet", "C# A");
        await SaveSearch(b, "dotnet", "C# B");
        var searchA = Assert.Single((await Json(await a.GetAsync("/api/searches"))).EnumerateArray());
        var searchB = Assert.Single((await Json(await b.GetAsync("/api/searches"))).EnumerateArray());
        Assert.Equal(("C# A", "C# B"), (searchA.GetProperty("query").GetString(), searchB.GetProperty("query").GetString()));
        Assert.NotEqual(searchA.GetProperty("id").GetInt32(), searchB.GetProperty("id").GetInt32());
        Assert.Empty((await Json(await _admin.GetAsync("/api/searches"))).EnumerateArray());

        // Резюме: начальные — у администратора, своё резюме A не видно B
        await Json(await a.PutAsJsonAsync("/api/resumes", new { name = "Резюме A", match = "C#", keywords = new[] { "c#" } }));
        Assert.Equal(["Резюме A"], await Names(a, "/api/resumes"));
        Assert.Empty(await Names(b, "/api/resumes"));
        Assert.Equal([".NET", "PHP"], await Names(_admin, "/api/resumes"));

        // Отклики и статистика — только свои
        await Import(a, "dotnet", "1");
        Assert.Equal(["1"], (await Vacancies(a)).Select(v => v.GetProperty("id").GetString()));
        Assert.Empty(await Vacancies(b));
        Assert.Empty(await Vacancies(b, "/api/queue"));
        Assert.Equal(1, (await Json(await a.GetAsync("/api/stats"))).GetProperty("Queued").GetInt32());
        Assert.All((await Json(await b.GetAsync("/api/stats"))).EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));
    }

    [Fact]
    public async Task OtherUsersVacancy_Is404_ImportGivesOwnApplication()
    {
        var (_, a) = await CreateUser("a@test.local");
        var (_, b) = await CreateUser("b@test.local");
        await SaveSearch(a, "a-search");
        await SaveSearch(b, "b-search");
        await Import(a, "a-search", "1");

        // Вакансия есть, но отклика у B нет — для него её нет
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/api/vacancies/1/status", new { status = "Applied" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/api/vacancies/1/review", new { approve = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsJsonAsync("/api/vacancies/1/questionnaire",
            new { questions = new[] { new { question = "Опыт?", type = "Text" } } })).StatusCode);

        // Импорт известной вакансии в свой поиск даёт B свой отклик; статус A не меняется
        await Import(b, "b-search", "1");
        var skipped = await Json(await b.PostAsJsonAsync("/api/vacancies/1/status", new { status = "Skipped", reason = "не подходит" }));
        Assert.Equal(("Skipped", "b-search"), (skipped.GetProperty("status").GetString(), skipped.GetProperty("searchName").GetString()));
        var vacancyA = Assert.Single(await Vacancies(a));
        Assert.Equal(("Queued", "a-search"), (vacancyA.GetProperty("status").GetString(), vacancyA.GetProperty("searchName").GetString()));
        Assert.Equal(1, await factory.WithDbAsync(db => db.Vacancies.CountAsync()));

        // Импорт в чужой поиск не проходит: поиск ищется среди своих
        Assert.Equal(HttpStatusCode.BadRequest, (await b.PostAsJsonAsync("/api/import", new { search = "a-search", vacancies = Array.Empty<object>() })).StatusCode);
    }

    [Fact]
    public async Task Collect_SharedVacancy_ApplicationPerSearchOwner_WithOwnRules()
    {
        var (_, a) = await CreateUser("a@test.local");
        var (_, b) = await CreateUser("b@test.local");
        await SaveSearch(a, "a-search");
        await SaveSearch(b, "b-search", "C#", "kafka");
        factory.Source.Add("10", "C# разработчик", "ASP.NET Core, Kafka");

        var collected = await Json(await _admin.PostAsync("/api/collect", null));
        Assert.Equal((2, 1, 1), (collected.GetProperty("added").GetInt32(), collected.GetProperty("queued").GetInt32(),
            collected.GetProperty("skipped").GetInt32()));

        // Вакансия одна и загружена один раз, отклики — у каждого владельца поиска со своими правилами
        Assert.Equal(1, factory.Source.DetailsLoaded);
        Assert.Equal((1, 2), await factory.WithDbAsync(async db => (await db.Vacancies.CountAsync(), await db.JobApplications.CountAsync())));

        var vacancyA = Assert.Single(await Vacancies(a));
        Assert.Equal(("10", "Queued", "a-search"), (vacancyA.GetProperty("id").GetString(), vacancyA.GetProperty("status").GetString(),
            vacancyA.GetProperty("searchName").GetString()));
        var vacancyB = Assert.Single(await Vacancies(b));
        Assert.Equal(("10", "Skipped", "b-search", "стоп-слово «kafka»"), (vacancyB.GetProperty("id").GetString(),
            vacancyB.GetProperty("status").GetString(), vacancyB.GetProperty("searchName").GetString(), vacancyB.GetProperty("statusReason").GetString()));
        Assert.Empty(await Vacancies(_admin));

        // Повторный сбор ничего не добавляет и не загружает
        Assert.Equal(0, (await Json(await _admin.PostAsync("/api/collect", null))).GetProperty("added").GetInt32());
        Assert.Equal(1, factory.Source.DetailsLoaded);
    }

    // Импорт с заданными названием, компанией и датой публикации (поиск по тексту, #141)
    private async Task ImportTitled(HttpClient client, string search, params (string Id, string Title, string Company, int DaysAgo)[] items)
    {
        await Json(await client.PostAsJsonAsync("/api/import", new
        {
            search,
            vacancies = items.Select(v => new
            {
                id = v.Id,
                title = v.Title,
                company = v.Company,
                description = "ASP.NET Core",
                publishedAt = DateTimeOffset.UtcNow.AddDays(-v.DaysAgo),
            }),
        }));
        await factory.ConfirmImportedAsync();
    }

    private static async Task<List<string?>> Ids(HttpClient client, string url) =>
        (await Vacancies(client, url)).Select(v => v.GetProperty("id").GetString()).ToList();

    [Fact]
    public async Task TextQuery_OwnVacancies_CaseInsensitive_TitleOrCompany()
    {
        var (idA, a) = await CreateUser("a@test.local");
        var (_, b) = await CreateUser("b@test.local");
        await SaveSearch(a, "a-search");
        await SaveSearch(b, "b-search");
        await ImportTitled(a, "a-search", ("1", "Ведущий C# разработчик", "Облако-9", 3), ("2", "PHP-разработчик", "Ёлка Софт", 1),
            ("3", "Тестировщик", "Облако-9", 2));
        await ImportTitled(b, "b-search", ("4", "C# разработчик", "Облако-9", 0));

        // Регистр не важен, слова — в названии или компании, свежие сверху; чужие вакансии не находятся
        Assert.Equal(["3", "1"], await Ids(a, "/api/vacancies?q=ОБЛАКО"));
        Assert.Equal(["1"], await Ids(a, "/api/vacancies?q=c%23 облако"));
        Assert.Equal(["2"], await Ids(a, "/api/vacancies?q=елка"));
        Assert.Equal(["4"], await Ids(b, "/api/vacancies?q=облако"));
        Assert.Empty(await Ids(_admin, "/api/vacancies?q=облако"));
        // Администратор — по userId, чужой userId пользователю — 403
        Assert.Equal(["3", "1"], await Ids(_admin, $"/api/vacancies?q=облако&userId={idA}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await b.GetAsync($"/api/vacancies?q=облако&userId={idA}")).StatusCode);

        // Короче 2 символов (без пробелов по краям) — пусто, а не весь список
        Assert.Empty(await Ids(a, "/api/vacancies?q=о"));
        Assert.Empty(await Ids(a, "/api/vacancies?q=%20%20р%20"));
        Assert.Equal(3, (await Ids(a, "/api/vacancies?view=all")).Count);
    }

    [Fact]
    public async Task TextQuery_LimitedTo20Freshest()
    {
        var (_, a) = await CreateUser("a@test.local");
        await SaveSearch(a, "a-search");
        await ImportTitled(a, "a-search", Enumerable.Range(1, 25).Select(i => ($"{i}", $"C# разработчик {i}", "Acme", i)).ToArray());

        var found = await Ids(a, "/api/vacancies?q=разработчик&take=100");
        Assert.Equal(Enumerable.Range(1, 20).Select(i => (string?)$"{i}"), found);
    }

    [Fact]
    public async Task UserIdParam_AdminReadsOthers_UserForbidden()
    {
        var (idA, a) = await CreateUser("a@test.local");
        var (_, b) = await CreateUser("b@test.local");
        await SaveSearch(a, "a-search");
        await Import(a, "a-search", "1");
        await Json(await a.PutAsJsonAsync("/api/resumes", new { name = "Резюме A", match = "C#" }));

        Assert.Equal(["1"], (await Vacancies(_admin, $"/api/vacancies?userId={idA}")).Select(v => v.GetProperty("id").GetString()));
        Assert.Equal(["a-search"], await Names(_admin, $"/api/searches?userId={idA}"));
        Assert.Equal(["Резюме A"], await Names(_admin, $"/api/resumes?userId={idA}"));
        Assert.Equal(1, (await Json(await _admin.GetAsync($"/api/stats?userId={idA}"))).GetProperty("Queued").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await _admin.GetAsync($"/api/report?userId={idA}")).StatusCode);

        // Свой id — можно, чужой — только администратору
        Assert.Equal(["1"], (await Vacancies(a, $"/api/vacancies?userId={idA}")).Select(v => v.GetProperty("id").GetString()));
        foreach (var url in new[] { "/api/vacancies", "/api/searches", "/api/resumes", "/api/stats", "/api/report" })
            Assert.Equal(HttpStatusCode.Forbidden, (await b.GetAsync($"{url}?userId={idA}")).StatusCode);
    }

    [Fact]
    public async Task Token_OwnersData_WithUserRole()
    {
        await SaveSearch(_admin, "admin-search");
        var key = factory.CreateTokenClient();

        Assert.Equal(["admin-search"], await Names(key, "/api/searches"));
        Assert.Equal([".NET", "PHP"], await Names(key, "/api/resumes"));
        await Import(key, "admin-search", "1");
        Assert.Equal(["1"], (await Vacancies(_admin)).Select(v => v.GetProperty("id").GetString()));

        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync("/api/collect", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync("/api/llm/check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.GetAsync("/api/users")).StatusCode);
        // Токен — роль User: чужие данные по ?userId недоступны
        var (idA, _) = await CreateUser("a@test.local");
        Assert.Equal(HttpStatusCode.Forbidden, (await key.GetAsync($"/api/vacancies?userId={idA}")).StatusCode);
    }

    [Fact]
    public async Task Startup_AdoptsOrphans_ExceptClashingWithAdmin()
    {
        await SaveSearch(_admin, "dotnet");
        await factory.WithDbAsync(async db =>
        {
            db.Searches.Add(SearchProfile.Create("orphan", "C#", null, null, null, true, userId: null));
            db.Searches.Add(SearchProfile.Create("dotnet", "PHP", null, null, null, true, userId: null));
            return await db.SaveChangesAsync();
        });

        await using (var scope = factory.Services.CreateAsyncScope())
            await IdentitySeeder.SeedAsync(scope.ServiceProvider);

        // Сирота перешёл администратору из Admin:Email; совпавший по имени с его поиском остался у владельца по умолчанию
        Assert.Equal(["dotnet", "orphan"], (await Names(_admin, "/api/searches")).Order());
        var left = await factory.WithDbAsync(db => db.Searches.Where(s => s.UserId == null).Select(s => s.Query).ToListAsync());
        Assert.Equal(["PHP"], left);
    }

    [Fact]
    public async Task Startup_AdoptedApplication_PointsToAdminsSameNameSearch()
    {
        await SaveSearch(_admin, "dotnet");
        await factory.WithDbAsync(async db =>
        {
            var orphan = SearchProfile.Create("dotnet", "PHP", null, null, null, true, userId: null);
            db.Searches.Add(orphan);
            await db.SaveChangesAsync();
            var vacancy = Vacancy.Create("50", "C# разработчик", "https://hh.ru/vacancy/50", "dotnet", DateTimeOffset.UtcNow);
            db.Vacancies.Add(vacancy);
            db.JobApplications.Add(JobApplication.Create(vacancy, null, DateTimeOffset.UtcNow, orphan.Id));
            return await db.SaveChangesAsync();
        });

        await using (var scope = factory.Services.CreateAsyncScope())
            await IdentitySeeder.SeedAsync(scope.ServiceProvider);

        // Отклик перешёл администратору, а его поиск остался ничейным (совпало имя): ссылка — на поиск администратора
        var row = await factory.WithDbAsync(db => db.JobApplications.Where(a => a.VacancyId == "50")
            .Select(a => new { a.UserId, SearchOwner = a.Search!.UserId }).SingleAsync());
        Assert.NotNull(row.UserId);
        Assert.Equal(row.UserId, row.SearchOwner);
        Assert.Equal("dotnet", Assert.Single(await Vacancies(_admin)).GetProperty("searchName").GetString());
    }
}
