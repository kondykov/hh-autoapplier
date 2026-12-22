using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Organizations;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HhAutoApplier.Tests.Api;

// Раздел «Организации» (#189): компании своих вакансий, досье, права, сбои поиска
[Collection(ApiCollection.Name)]
public class OrganizationsApiTests(ApiFactory factory) : IAsyncLifetime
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

    private static OrganizationSearchAnswer Answer(string about, bool sources = true) => new(
        $"## Кратко\n{about}\n## На что обратить внимание\nне нашёл", sources ? [new OrganizationSource("a.example", "https://a.example/")] : [],
        "<div>acme</div>", sources ? null : OrganizationResearch.NoSources, "gemini-test", 100, 50, "запрос", "итог", OrganizationResearch.Connection);

    private Task<HttpResponseMessage> Research(string name, HttpClient? client = null) =>
        (client ?? _admin).PostAsJsonAsync("/api/organizations/research", new { name });

    private async Task<JsonElement> Profile(string name, HttpClient? client = null) =>
        (await Json(await (client ?? _admin).GetAsync($"/api/organizations/profile?name={Uri.EscapeDataString(name)}")));

    private async Task Vacancies(params (string Id, string Company)[] cards)
    {
        await Json(await _admin.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#" }));
        await Json(await _admin.PostAsJsonAsync("/api/import", new
        {
            search = "dotnet",
            vacancies = cards.Select(c => new { id = c.Id, title = $"C# {c.Id}", company = c.Company, area = "Москва", description = "" })
        }));
    }

    [Fact]
    public async Task Список_компаний_досье_и_журнал()
    {
        await Vacancies(("1", "Acme"), ("2", "ACME"), ("3", "Beta"));
        factory.Organizations.IsConfigured = true;
        factory.Organizations.Answers.Enqueue(Answer("Делает CRM"));

        var before = await Json(await _admin.GetAsync("/api/organizations"));
        Assert.Equal(2, before.GetProperty("total").GetInt32());
        Assert.Equal(2, before.GetProperty("items")[0].GetProperty("vacancies").GetInt32());

        await Json(await Research("acme"));

        var question = Assert.Single(factory.Organizations.Questions);
        Assert.Contains(question.Vacancies, v => v is { Id: "1", Site: "hh", Title: "C# 1", Area: "Москва" });
        var acme = await Profile("Acme");
        Assert.Contains("Делает CRM", acme.GetProperty("profile").GetProperty("text").GetString());
        Assert.Equal("https://a.example/", acme.GetProperty("profile").GetProperty("sources")[0].GetProperty("url").GetString());
        Assert.Equal(2, acme.GetProperty("vacancies").GetArrayLength());
        var found = await Json(await _admin.GetAsync("/api/organizations?q=acm"));
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("researchedAt").ValueKind);

        // Текст ответа в журнал не попадает: его читает и администратор
        var call = await factory.WithDbAsync(db => db.LlmCalls.SingleAsync());
        Assert.Equal((OrganizationResearch.Purpose, OrganizationResearch.Connection), (call.Purpose, call.Connection));
        Assert.DoesNotContain("CRM", call.Response);
    }

    [Fact]
    public async Task Обновление_заменяет_а_ответ_без_источников_оставляет_прежнее()
    {
        factory.Organizations.IsConfigured = true;
        factory.Organizations.Answers.Enqueue(Answer("первое"));
        factory.Organizations.Answers.Enqueue(Answer("второе"));
        factory.Organizations.Answers.Enqueue(Answer("по памяти", sources: false));

        await Json(await Research("Gamma"));
        await Json(await Research(" gamma "));
        var refused = await Research("Gamma");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Contains("источников нет", await refused.Content.ReadAsStringAsync());
        Assert.Contains("второе", (await Profile("Gamma")).GetProperty("profile").GetProperty("text").GetString());
        Assert.Equal(1, await factory.WithDbAsync(db => db.OrganizationProfiles.CountAsync()));
    }

    [Fact]
    public async Task Досье_видит_только_тот_кто_запросил()
    {
        await Json(await _admin.PostAsJsonAsync("/api/users", new { email = "b@test.local", password = Password, role = "User" }));
        var user = factory.CreateLoggedInClient("b@test.local", Password);
        factory.Organizations.IsConfigured = true;
        factory.Organizations.Answers.Enqueue(Answer("Делает CRM"));
        await Json(await Research("Acme", user));

        Assert.Equal(JsonValueKind.Object, (await Profile("Acme", user)).GetProperty("profile").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await Profile("Acme")).GetProperty("profile").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync("/api/organizations/profile?name=Acme")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await user.DeleteAsync("/api/organizations/profile?name=Acme")).StatusCode);
    }

    [Fact]
    public async Task Повторный_запрос_во_время_поиска_409()
    {
        factory.Organizations.IsConfigured = true;
        factory.Organizations.Answers.Enqueue(Answer("Делает CRM"));
        HttpStatusCode? second = null;
        factory.Organizations.WhileSearching = async () => second = (await Research("ACME")).StatusCode;

        await Json(await Research("Acme"));

        Assert.Equal(HttpStatusCode.Conflict, second);
        Assert.Single(factory.Organizations.Questions);
    }

    [Fact]
    public async Task Не_настроен_сбой_провайдера_и_пустое_название()
    {
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Research("Acme")).StatusCode);
        factory.Organizations.IsConfigured = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Research("Acme")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Research(" ")).StatusCode);
        Assert.Equal("Gemini ответил 429", await factory.WithDbAsync(db => db.LlmCalls.Select(c => c.Error!.Replace("LLM недоступна: ", "")).SingleAsync()));
    }

    [Fact]
    public async Task Старше_двух_лет_удаляется()
    {
        factory.Organizations.IsConfigured = true;
        factory.Organizations.Answers.Enqueue(Answer("старое"));
        factory.Organizations.Answers.Enqueue(Answer("свежее"));
        await Json(await Research("Старая"));
        await Json(await Research("Свежая"));
        await factory.WithDbAsync(db => db.OrganizationProfiles.Where(p => p.Name == "Старая")
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.ResearchedAt, DateTimeOffset.UtcNow - OrganizationProfile.Retention - TimeSpan.FromDays(1))));

        await using var scope = factory.Services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<PurgeOrganizationProfilesCommandHandler>().Handle(new PurgeOrganizationProfilesCommand()));
        Assert.Equal("Свежая", await factory.WithDbAsync(db => db.OrganizationProfiles.Select(p => p.Name).SingleAsync()));
    }
}
