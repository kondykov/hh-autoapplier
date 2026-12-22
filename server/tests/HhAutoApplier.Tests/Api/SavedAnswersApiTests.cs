using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Application.Llm;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Tests.Api;

// Сохранённые ответы анкет (#205): одобренное на проверке подставляется в такие же вопросы без LLM, у каждого пользователя своё
[Collection(ApiCollection.Name)]
public class SavedAnswersApiTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Password = "user-password-1";

    private const string Saved = "/api/profile/answers";

    private static readonly object Office = new { question = "Готовы к офису?", type = "Radio", options = new[] { "Да", "Нет" } };

    private static readonly object Salary = new { question = "Зарплатные ожидания?", type = "Text" };

    private static readonly object Why = new { question = "Почему хотите к нам?", type = "Text" };

    private readonly HttpClient _admin = factory.CreateApiClient();

    public async Task InitializeAsync()
    {
        await factory.ResetAsync();
        await Prepare(_admin, "1", "2");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    // Вакансии сразу в очереди: LLM при импорте не настроена
    private async Task Prepare(HttpClient client, params string[] ids)
    {
        factory.Llm.Configured = false;
        await Json(await client.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#" }));
        await Json(await client.PostAsJsonAsync("/api/import", new
        {
            search = "dotnet",
            vacancies = ids.Select(id => new { id, title = $"C# разработчик {id}", company = $"Acme{id}", description = $"ASP.NET Core {id}" }),
        }));
        await factory.ConfirmImportedAsync();
        factory.Llm.Configured = true;
    }

    // Анкета от расширения и проход ответов; llm — ответ модели, null — запроса к ней быть не должно
    private async Task<JsonElement> Ask(HttpClient client, string id, object[] questions, string? llm)
    {
        await Json(await client.PostAsJsonAsync($"/api/vacancies/{id}/questionnaire", new { questions }));
        if (llm is not null)
            factory.Llm.Answers.Enqueue(llm);
        var calls = factory.Llm.Calls;
        await Json(await _admin.PostAsJsonAsync("/api/llm/answers", new { limit = 10 }));
        Assert.Equal(calls + (llm is null ? 0 : 1), factory.Llm.Calls);
        return (await Json(await client.GetAsync("/api/vacancies"))).EnumerateArray().Single(v => v.GetProperty("id").GetString() == id);
    }

    private static async Task Approve(HttpClient client, string id, params string[][] answers) =>
        await Json(await client.PostAsJsonAsync($"/api/vacancies/{id}/review", new { approve = true, answers }));

    private static async Task<List<JsonElement>> List(HttpClient client, string url = Saved) => (await Json(await client.GetAsync(url))).EnumerateArray().ToList();

    private static (string?, string?) State(JsonElement v) => (v.GetProperty("status").GetString(), v.GetProperty("statusReason").GetString());

    private static List<(string?, bool)> Answers(JsonElement v) => v.GetProperty("questions").EnumerateArray()
        .Select(q => (q.GetProperty("answer")[0].GetString(), q.GetProperty("remembered").GetBoolean())).ToList();

    [Fact]
    public async Task Approved_AnswersSameQuestions_WithoutLlm_TextStillReviewed()
    {
        var first = await Ask(_admin, "1", [Office, Salary, Why], """{"answers": ["Да", "готов обсудить", "интересный продукт"]}""");
        Assert.Equal([("Да", false), ("готов обсудить", false), ("интересный продукт", false)], Answers(first));
        Assert.Empty(await List(_admin));
        await Approve(_admin, "1", ["Нет"], ["от 250 000 ₽"], ["интересный продукт"]);
        // О самом работодателе — не запоминается
        Assert.Equal(["Готовы к офису?", "Зарплатные ожидания?"], (await List(_admin)).Select(a => a.GetProperty("question").GetString()).Order());

        var second = await Ask(_admin, "2", [Salary, Office], null);
        Assert.Equal(("Review", "анкета: проверить сохранённые ответы"), State(second));
        Assert.Equal([("от 250 000 ₽", true), ("Нет", true)], Answers(second));

        // Повторное одобрение обновляет ответ, а не заводит второй
        await Approve(_admin, "2", ["от 300 000 ₽"], ["Нет"]);
        var saved = await List(_admin);
        Assert.Equal(2, saved.Count);
        Assert.Contains(saved, a => a.GetProperty("answer")[0].GetString() == "от 300 000 ₽");
    }

    [Fact]
    public async Task OnlyOptions_GoToQueue_AsWithLlm()
    {
        await Ask(_admin, "1", [Office, Salary], """{"answers": ["Да", "готов обсудить"]}""");
        await Approve(_admin, "1", ["Нет"], ["готов обсудить"]);

        var second = await Ask(_admin, "2", [Office], null);
        Assert.Equal(("Queued", "анкета: сохранённые ответы"), State(second));
        Assert.Equal([("Нет", true)], Answers(second));
    }

    // Часть вопросов новая: LLM отвечает на них, а одобренное человеком не меняет; его цифры не «не из фактов»
    [Fact]
    public async Task PartlyKnown_LlmAnswersTheRest()
    {
        await Ask(_admin, "1", [Salary], """{"answers": ["готов обсудить"]}""");
        await Approve(_admin, "1", ["от 250 000 ₽"]);

        var second = await Ask(_admin, "2", [Why, Salary], """{"answers": ["сильная команда", "от 900 000 ₽"]}""");
        Assert.Equal(("Review", "анкета: проверить ответы LLM"), State(second));
        Assert.Equal([("сильная команда", false), ("от 250 000 ₽", true)], Answers(second));
    }

    [Fact]
    public async Task StaleOrForgotten_AsksLlmAgain()
    {
        await Ask(_admin, "1", [Salary], """{"answers": ["готов обсудить"]}""");
        await Approve(_admin, "1", ["от 250 000 ₽"]);
        await factory.WithDbAsync(db => db.SavedAnswers.ExecuteUpdateAsync(s => s.SetProperty(a => a.ConfirmedAt, DateTimeOffset.UtcNow.AddDays(-31))));
        var stale = Assert.Single(await List(_admin));
        Assert.True(stale.GetProperty("stale").GetBoolean());
        Assert.Equal([("готов обсудить", false)], Answers(await Ask(_admin, "2", [Salary], """{"answers": ["готов обсудить"]}""")));

        var id = stale.GetProperty("id").GetInt32();
        var changed = await Json(await _admin.PutAsJsonAsync($"{Saved}/{id}", new { answer = new[] { "от 270 000 ₽" } }));
        Assert.Equal((false, "от 270 000 ₽"), (changed.GetProperty("stale").GetBoolean(), changed.GetProperty("answer")[0].GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync($"{Saved}/{id}", new { answer = Array.Empty<string>() })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"{Saved}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.DeleteAsync($"{Saved}/{id}")).StatusCode);
        Assert.Empty(await List(_admin));
    }

    [Fact]
    public async Task OtherUser_NeitherSeesNorUses()
    {
        await Ask(_admin, "1", [Salary], """{"answers": ["готов обсудить"]}""");
        await Approve(_admin, "1", ["от 250 000 ₽"]);
        var id = Assert.Single(await List(_admin)).GetProperty("id").GetInt32();

        var user = await Json(await _admin.PostAsJsonAsync("/api/users", new { email = "user@test.local", password = Password, role = "User" }));
        var other = factory.CreateLoggedInClient("user@test.local", Password);
        await Prepare(other, "3");
        Assert.Empty(await List(other));
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{Saved}/{id}", new { answer = new[] { "1" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Saved}/{id}")).StatusCode);
        var admin = await _admin.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"{Saved}?userId={admin.GetProperty("id").GetString()}")).StatusCode);
        Assert.Equal([("готов обсудить", false)], Answers(await Ask(other, "3", [Salary], """{"answers": ["готов обсудить"]}""")));

        // Администратор смотрит чужие, свои при этом не меняются
        await Approve(other, "3", ["от 100 000 ₽"]);
        Assert.Equal("от 100 000 ₽", Assert.Single(await List(_admin, $"{Saved}?userId={user.GetProperty("id").GetString()}")).GetProperty("answer")[0].GetString());
        Assert.Equal("от 250 000 ₽", Assert.Single(await List(_admin)).GetProperty("answer")[0].GetString());
    }

    // Анкеты, записанные до #205, без поля Remembered; после отката и возврата — с лишним или без него
    [Fact]
    public async Task OldQuestionnaireJson_WithoutMark_IsRead()
    {
        await Ask(_admin, "1", [Salary], """{"answers": ["готов обсудить"]}""");
        await factory.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            """UPDATE "JobApplications" SET "Questions" = (SELECT jsonb_agg(q - 'Remembered' || '{{"Later": 1}}') FROM jsonb_array_elements("Questions") q) WHERE jsonb_array_length("Questions") > 0"""));

        var v = (await Json(await _admin.GetAsync("/api/vacancies?status=Review"))).EnumerateArray().Single();
        Assert.Equal([("готов обсудить", false)], Answers(v));
        await Approve(_admin, "1", ["от 250 000 ₽"]);
        Assert.Single(await List(_admin));
    }
}
