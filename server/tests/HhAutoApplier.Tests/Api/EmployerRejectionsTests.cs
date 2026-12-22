using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Domain.Dialogs;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// История отказов работодателя на карточке вакансии (#91)
[Collection(ApiCollection.Name)]
public class EmployerRejectionsTests(ApiFactory factory) : IAsyncLifetime
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly HttpClient _admin = factory.CreateApiClient();

    public async Task InitializeAsync() => await factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object Chat(long chatId, string? vacancyId, string? state, int days, string company) =>
        new { chatId, vacancyId, title = $"Чат {chatId}", company, state, messageId = chatId * 10, text = "Здравствуйте!", at = At.AddDays(days), fromEmployer = true };

    private async Task<JsonElement> Rejections(HttpClient client, string id)
    {
        var list = await Json(await client.GetAsync("/api/vacancies?take=100"));
        return list.EnumerateArray().Single(v => v.GetProperty("id").GetString() == id).GetProperty("employerRejections");
    }

    private async Task Vacancies(params (string Id, string Company)[] cards)
    {
        await Json(await _admin.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#" }));
        await Json(await _admin.PostAsJsonAsync("/api/import", new
        {
            search = "dotnet",
            vacancies = cards.Select(c => new { id = c.Id, title = $"C# {c.Id}", company = c.Company, description = "", salaryCurrency = "RUR", workFormat = "Удалённо" }),
        }));
        await factory.ConfirmImportedAsync();
    }

    [Fact]
    public async Task Card_ShowsOtherRejectionsOfSameEmployer()
    {
        await Vacancies(("1", "ООО «Ромашка»"), ("2", "Ромашка"), ("3", "РОМАШКА, ООО"), ("4", "Лютик"), ("5", "Ромашка"));
        foreach (var id in new[] { "1", "2", "4", "5" })
            await Json(await _admin.PostAsJsonAsync($"/api/vacancies/{id}/status", new { status = "Applied" }));
        await Json(await _admin.PostAsJsonAsync("/api/dialogs", new
        {
            chats = new[]
            {
                Chat(11, "1", "DISCARD", 1, "Ромашка"),
                // Текст похож на отказ, состояние hh.ru прежнее: вид поставит LLM
                Chat(12, "2", "RESPONSE", 3, "Ромашка"),
                Chat(14, "4", "DISCARD", 4, "Лютик"),
                // Откликались в обход системы: вакансии в базе нет
                Chat(15, "777", "DISCARD", 2, "Ромашка"),
            },
        }));
        // Отказ отметило расширение, сообщения нет — дата из истории отклика
        await Json(await _admin.PostAsJsonAsync("/api/vacancies/5/status", new { status = "Rejected" }));

        var before = await Rejections(_admin, "3");
        Assert.Equal(3, before.GetProperty("count").GetInt32());

        await factory.WithDbAsync(async db =>
        {
            var message = await db.EmployerMessages.SingleAsync(m => m.ChatId == 12);
            message.ApplyAnalysis(DialogKind.Rejection, "отказ", null, "test", At);
            return await db.SaveChangesAsync();
        });

        var rejections = await Rejections(_admin, "3");
        Assert.Equal(4, rejections.GetProperty("count").GetInt32());
        var items = rejections.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["5", "2", "777", "1"], items.Select(i => i.GetProperty("vacancyId").GetString()));
        Assert.Equal(["Discard", "Chat", "Discard", "Discard"], items.Select(i => i.GetProperty("kind").GetString()));
        Assert.Equal(At.AddDays(1), items[3].GetProperty("at").GetDateTimeOffset());
        Assert.Equal("https://hh.ru/vacancy/777", items[2].GetProperty("url").GetString());
        Assert.Equal(items[0].GetProperty("at").GetDateTimeOffset(), rejections.GetProperty("lastAt").GetDateTimeOffset());

        // Свой отказ в счёт не идёт; у другого работодателя других отказов нет
        Assert.Equal(3, (await Rejections(_admin, "1")).GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await Rejections(_admin, "4")).ValueKind);
        // Справка: статус вакансии от чужих отказов не меняется
        Assert.NotEqual(VacancyStatus.Skipped, await factory.WithDbAsync(db => db.JobApplications.Where(a => a.VacancyId == "3").Select(a => a.Status).SingleAsync()));
    }

    // Работодатель отказал текстом, а потом написал ещё: отказ остаётся в истории со своей датой
    [Fact]
    public async Task ChatRejection_SurvivesNextMessage()
    {
        await Vacancies(("1", "Ромашка"), ("2", "Ромашка"));
        await Json(await _admin.PostAsJsonAsync("/api/vacancies/1/status", new { status = "Applied" }));
        await Json(await _admin.PostAsJsonAsync("/api/dialogs", new { chats = new[] { Chat(11, "1", "RESPONSE", 1, "Ромашка") } }));
        await factory.WithDbAsync(async db =>
        {
            var message = await db.EmployerMessages.SingleAsync(m => m.ChatId == 11);
            message.ApplyAnalysis(DialogKind.Rejection, "отказ", null, "test", At);
            return await db.SaveChangesAsync();
        });

        await Json(await _admin.PostAsJsonAsync("/api/dialogs", new
        {
            chats = new[]
            {
                new { chatId = 11, vacancyId = "1", title = "Чат 11", company = "Ромашка", state = "RESPONSE", messageId = 111, text = "Удачи!", at = At.AddDays(5), fromEmployer = true },
            },
        }));

        var rejections = await Rejections(_admin, "2");
        Assert.Equal(1, rejections.GetProperty("count").GetInt32());
        var item = rejections.GetProperty("items")[0];
        Assert.Equal("Chat", item.GetProperty("kind").GetString());
        Assert.Equal(At.AddDays(1), item.GetProperty("at").GetDateTimeOffset());
    }

    [Fact]
    public async Task Card_WithoutCompany_HasNoHistory()
    {
        await Vacancies(("1", ""), ("2", ""));
        await Json(await _admin.PostAsJsonAsync("/api/vacancies/1/status", new { status = "Applied" }));
        await Json(await _admin.PostAsJsonAsync("/api/vacancies/1/status", new { status = "Rejected" }));

        Assert.Equal(JsonValueKind.Null, (await Rejections(_admin, "2")).ValueKind);
    }

    [Theory]
    [InlineData("ООО «Ромашка»", "ромашка")]
    [InlineData("Ромашка, ООО", "ромашка")]
    [InlineData("АО \"Зелёный  Дом\"", "зеленый дом")]
    [InlineData("Аорта", "аорта")]
    [InlineData("  ", "")]
    public void EmployerKey_IgnoresFormQuotesAndCase(string company, string key) => Assert.Equal(key, EmployerName.Key(company));
}
