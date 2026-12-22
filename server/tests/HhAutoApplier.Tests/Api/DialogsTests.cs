using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Dialogs;
using HhAutoApplier.Application.Commands.Notifications;
using HhAutoApplier.Application.Commands.Telegram;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Dialogs;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Vacancies;
using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HhAutoApplier.Tests.Api;

// Ответы работодателей (#26): приём чатов от расширения, статусы откликов, автоответ на отказ, разбор LLM и Telegram
[Collection(ApiCollection.Name)]
public class DialogsTests(ApiFactory factory) : IAsyncLifetime
{
    private static readonly DateTimeOffset Old = new(2026, 10, 20, 9, 0, 0, TimeSpan.Zero);

    private readonly HttpClient _admin = factory.CreateApiClient();

    public async Task InitializeAsync() => await factory.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private static object Chat(long chatId, string vacancyId, string? state, long messageId, DateTimeOffset at, bool fromEmployer = true, string text = "Здравствуйте!") =>
        new { chatId, vacancyId, title = $"C# {vacancyId}", company = "Acme", state, messageId, text, at, fromEmployer };

    private async Task<JsonElement> Import(params object[] chats) =>
        await Json(await _admin.PostAsJsonAsync("/api/dialogs", new { chats }));

    // Отклики администратора на вакансии 1–3 отправлены
    private async Task Applied()
    {
        await Json(await _admin.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#" }));
        object Card(string id) => new { id, title = $"C# {id}", company = "Acme", description = "", salaryCurrency = "RUR", workFormat = "Удалённо" };
        await Json(await _admin.PostAsJsonAsync("/api/import", new { search = "dotnet", vacancies = new[] { Card("1"), Card("2"), Card("3") } }));
        await factory.ConfirmImportedAsync();
        foreach (var id in new[] { "1", "2", "3" })
            await Json(await _admin.PostAsJsonAsync($"/api/vacancies/{id}/status", new { status = "Applied" }));
    }

    private Task<VacancyStatus> StatusOf(string id) =>
        factory.WithDbAsync(db => db.JobApplications.Where(a => a.VacancyId == id).Select(a => a.Status).SingleAsync());

    [Fact]
    public async Task ExternalLinks_OnlyNewFormsAndTests_ResolveWithoutHandlingChat()
    {
        await Import(Chat(11, "1", "RESPONSE", 101, Old, text: "Архивная анкета https://forms.gle/old"));
        var now = DateTimeOffset.UtcNow.AddMinutes(1);
        var imported = await Import(
            Chat(11, "1", "RESPONSE", 102, now, text: "Заполните forms.gle/new и пройдите https://hiringscore.ai/test. https://hh.ru/other"),
            Chat(12, "2", "DISCARD", 201, now, text: "К сожалению, отказ. https://forms.gle/refusal"),
            Chat(13, "3", "RESPONSE", 301, now, text: "Наш сайт https://forms.gle.evil.com/path"));
        Assert.Equal(2, imported.GetProperty("externalLinks").GetInt32());
        var duplicate = await Import(Chat(11, "1", "RESPONSE", 103, now, text: "Напоминаем: https://forms.gle/new"));
        Assert.Equal(0, duplicate.GetProperty("externalLinks").GetInt32());

        var links = await Json(await _admin.GetAsync("/api/dialogs/external-links"));
        Assert.Equal(2, links.GetArrayLength());
        var form = links.EnumerateArray().Single(link => link.GetProperty("kind").GetString() == "Form");
        Assert.Equal("https://forms.gle/new", form.GetProperty("url").GetString());
        var endpoint = $"/api/dialogs/11/external-links/{form.GetProperty("key").GetString()}";
        await Json(await _admin.PostAsJsonAsync(endpoint, new { decision = "Remind" }));
        var done = await Json(await _admin.PostAsJsonAsync(endpoint, new { decision = "Complete" }));
        Assert.Equal("Completed", done.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, done.GetProperty("remindAt").ValueKind);
        Assert.False(await factory.WithDbAsync(db => db.EmployerMessages.AnyAsync(message => message.ChatId == 11 && message.HandledAt != null)));
    }

    [Fact]
    public async Task ExternalLinks_AnalysisCannotInsertOrReplaceAddress()
    {
        await Import(Chat(11, "1", "RESPONSE", 101, Old));
        await Import(Chat(11, "1", "RESPONSE", 102, DateTimeOffset.UtcNow.AddMinutes(1), text: "Форма https://forms.gle/actual"));
        factory.Llm.Configured = true;
        factory.Llm.Answers.Enqueue("""{"kind":"other","summary":"Внешний адрес","externalActions":[{"key":"0000000000000000","url":"https://forms.gle/injected"}]}""");
        await InScope(services => services.GetRequiredService<AnalyzeDialogsCommandHandler>().Handle(new AnalyzeDialogsCommand()));

        Assert.Empty((await Json(await _admin.GetAsync("/api/dialogs/external-links"))).EnumerateArray());
        var stored = await factory.WithDbAsync(async db => (await db.EmployerMessages.SingleAsync()).ExternalLinks.Single().Url);
        Assert.Equal("https://forms.gle/actual", stored);
    }

    [Fact]
    public async Task ExternalLinks_FallbackNotificationIsImportantAndQueuedOnce()
    {
        factory.Telegram.Configured = true;
        var code = (await Json(await _admin.PostAsync("/api/telegram/link", null))).GetProperty("code").GetString()!;
        await InScope(services => services.GetRequiredService<HandleTelegramMessageCommandHandler>().Handle(
            new HandleTelegramMessageCommand { ChatId = 100, IsPrivate = true, Text = $"/start {code}" }));
        await Import(Chat(11, "1", "RESPONSE", 101, Old));
        await Import(Chat(11, "1", "RESPONSE", 102, DateTimeOffset.UtcNow.AddMinutes(1), text: "Заполните https://forms.gle/first"));

        async Task<int> Notify() => await InScope(services => services.GetRequiredService<NotifyEmployerLinksCommandHandler>()
            .Handle(new NotifyEmployerLinksCommand()));
        Assert.Equal(1, await Notify());
        Assert.Equal(0, await Notify());
        var notification = await factory.WithDbAsync(db => db.Notifications.SingleAsync(item => item.Kind == NotificationKind.ExternalLink));
        Assert.Equal(NotificationDelivery.Important, BotTexts.Delivery(notification.Kind));
        var buttons = BotTexts.NotificationButtons(notification.Kind, notification.Key, null, notification.Text).SelectMany(row => row);
        Assert.Contains(buttons, button => button.Url == "https://forms.gle/first");
    }

    [Fact]
    public async Task Import_SetsStatuses_AutoReplyOnlyForNewRejections()
    {
        await Applied();

        // Первый сбор: старый отказ и собеседование (#122 — отдельный статус); свой последний ответ работодателю не сохраняется
        var first = await Import(Chat(11, "1", "DISCARD", 101, Old), Chat(12, "2", "INTERVIEW", 102, Old), Chat(13, "3", "RESPONSE", 103, Old, fromEmployer: false));
        Assert.Equal((3, 2, 1, 0, 1), (first.GetProperty("received").GetInt32(), first.GetProperty("newMessages").GetInt32(),
            first.GetProperty("rejected").GetInt32(), first.GetProperty("invited").GetInt32(), first.GetProperty("interviews").GetInt32()));
        Assert.Empty(first.GetProperty("autoReplies").EnumerateArray());
        Assert.Equal(VacancyStatus.Rejected, await StatusOf("1"));
        Assert.Equal(VacancyStatus.Interview, await StatusOf("2"));
        Assert.Equal(VacancyStatus.Applied, await StatusOf("3"));

        // Повтор того же сбора ничего не меняет; новый отказ после собеседования — с автоответом
        var second = await Import(Chat(11, "1", "DISCARD", 101, Old), Chat(12, "2", "DISCARD", 104, DateTimeOffset.UtcNow.AddMinutes(1)));
        Assert.Equal(1, second.GetProperty("newMessages").GetInt32());
        Assert.Equal(VacancyStatus.Rejected, await StatusOf("2"));
        var reply = Assert.Single(second.GetProperty("autoReplies").EnumerateArray());
        Assert.Equal(12, reply.GetProperty("chatId").GetInt64());
        Assert.Equal(104, reply.GetProperty("messageId").GetInt64());

        Assert.Equal(HttpStatusCode.Conflict,
            (await _admin.PostAsJsonAsync("/api/dialogs/12/auto-reply", new { sent = true, messageId = 102 })).StatusCode);
        await Json(await _admin.PostAsJsonAsync("/api/dialogs/12/auto-reply", new { sent = true, messageId = 104 }));
        Assert.Equal(HttpStatusCode.Conflict, (await _admin.PostAsJsonAsync("/api/dialogs/12/auto-reply", new { sent = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PostAsJsonAsync("/api/dialogs/99/auto-reply", new { sent = true })).StatusCode);

        var dialogs = await Json(await _admin.GetAsync("/api/dialogs"));
        Assert.Equal(2, dialogs.GetArrayLength());
        Assert.Equal("Sent", dialogs.EnumerateArray().Single(d => d.GetProperty("chatId").GetInt64() == 12).GetProperty("autoReply").GetString());
        // Отказ с автоответом обработан; старый отказ — нет
        Assert.Single((await Json(await _admin.GetAsync("/api/dialogs?handled=false"))).EnumerateArray());
    }

    [Fact]
    public async Task Import_ChatFindsLostApplication_AppliedThenRejected()
    {
        await Applied();
        // Расширение не сообщило отклик: на сервере Failed, а на hh.ru есть чат с отказом
        await Json(await _admin.PostAsJsonAsync("/api/import", new { search = "dotnet", vacancies = new[] { new { id = "4", title = "C# 4", company = "Acme", description = "", salaryCurrency = "RUR", workFormat = "Удалённо" } } }));
        await Json(await _admin.PostAsJsonAsync("/api/vacancies/4/status", new { status = "Failed", reason = "форма не открылась" }));

        var result = await Import(Chat(31, "4", "DISCARD", 301, Old));

        Assert.Equal((1, 1), (result.GetProperty("recovered").GetInt32(), result.GetProperty("rejected").GetInt32()));
        Assert.Equal(VacancyStatus.Rejected, await StatusOf("4"));
    }

    // MarkApplied из Pending запрещён, но чат доказывает, что отклик уже у работодателя (#60)
    [Fact]
    public async Task Import_ChatFindsApplicationNotYetEvaluated_Recovered()
    {
        await Json(await _admin.PutAsJsonAsync("/api/searches", new { name = "dotnet", query = "C#" }));
        factory.Llm.Configured = true;
        await Json(await _admin.PostAsJsonAsync("/api/import", new { search = "dotnet", vacancies = new[] { new { id = "5", title = "C# 5", company = "Acme", description = "", salaryCurrency = "RUR", workFormat = "Удалённо" } } }));
        await factory.ConfirmImportedAsync();
        Assert.Equal(VacancyStatus.Pending, await StatusOf("5"));

        var result = await Import(Chat(51, "5", "RESPONSE", 501, Old));

        Assert.Equal(1, result.GetProperty("recovered").GetInt32());
        Assert.Equal(VacancyStatus.Applied, await StatusOf("5"));
    }

    private sealed class Owner(Guid id) : ICurrentUser
    {
        public Guid? Id => id;

        public string Name => "owner";

        public string Role => "User";

        public bool ViaApiKey => false;
    }

    // Две вкладки: второй запрос записывает тот же чат между чтением и сохранением первого (#60)
    [Fact]
    public async Task Import_SameChatConcurrently_Conflict()
    {
        var admin = await factory.WithDbAsync(async db => (await db.Users.SingleAsync(u => u.Email == ApiFactory.AdminEmail)).Id);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.SavingChanges += (_, _) =>
        {
            using var other = factory.Services.CreateScope();
            var rival = other.ServiceProvider.GetRequiredService<AppDbContext>();
            rival.EmployerMessages.Add(EmployerMessage.Create(admin, 41, null, "C#", "Acme", 401, "Здравствуйте!", Old, "RESPONSE", Old, false));
            rival.SaveChanges();
        };
        var chat = new DialogChat { ChatId = 41, Title = "C#", Company = "Acme", State = "RESPONSE", MessageId = 401, Text = "Здравствуйте!", At = Old, FromEmployer = true };

        var result = await new ImportDialogsCommandHandler(db, new Owner(admin), TimeProvider.System).Handle(new ImportDialogsCommand { Chats = [chat] });

        Assert.True(result.IsT1);
        Assert.Equal(1, await factory.WithDbAsync(d => d.EmployerMessages.CountAsync(m => m.ChatId == 41)));
    }

    [Fact]
    public async Task Analysis_InvitationToTelegram_ParsedOrOther()
    {
        await Applied();
        factory.Telegram.Configured = true;
        var code = (await Json(await _admin.PostAsync("/api/telegram/link", null))).GetProperty("code").GetString()!;
        await InScope(sp => sp.GetRequiredService<HandleTelegramMessageCommandHandler>()
            .Handle(new HandleTelegramMessageCommand { ChatId = 100, IsPrivate = true, Text = $"/start {code}", Username = "owner" }));

        await Import(Chat(21, "1", "INTERVIEW", 201, Old, text: "Приглашаем на звонок завтра"), Chat(22, "2", "RESPONSE", 202, Old, text: "???"), Chat(23, "3", "DISCARD", 203, Old));

        factory.Llm.Configured = true;
        factory.Llm.Answers.Enqueue("""{"kind": "invitation", "summary": "звонок завтра", "reply": "Спасибо! Удобно [время]."}""");
        factory.Llm.Answers.Enqueue("не JSON");
        var result = await InScope(sp => sp.GetRequiredService<AnalyzeDialogsCommandHandler>().Handle(new AnalyzeDialogsCommand()));
        Assert.Equal((1, 1, 0), (result.AsT0.Analyzed, result.AsT0.Failed, result.AsT0.Remaining));
        // Отказ LLM не разбирала
        Assert.Equal(2, factory.Llm.Calls);

        var dialogs = (await Json(await _admin.GetAsync("/api/dialogs"))).EnumerateArray().ToDictionary(d => d.GetProperty("chatId").GetInt64());
        Assert.Equal("Invitation", dialogs[21].GetProperty("kind").GetString());
        Assert.Equal("Спасибо! Удобно [время].", dialogs[21].GetProperty("suggestedReply").GetString());
        Assert.Equal("Other", dialogs[22].GetProperty("kind").GetString());
        Assert.Equal("Rejection", dialogs[23].GetProperty("kind").GetString());

        var notification = Assert.Single(await factory.WithDbAsync(db => db.Notifications.Where(n => n.Kind == NotificationKind.EmployerReply).ToListAsync()));
        Assert.Contains("Приглашение: C# 1", notification.Text);
        Assert.Contains("https://hh.ru/chat/21", notification.Text);
        Assert.Contains("Удобно [время]", notification.Text);

        // «Обработано» из Telegram — как в веб-интерфейсе; чужой чат не найти
        var press = (long chat, string data) => InScope(sp => sp.GetRequiredService<HandleTelegramCallbackCommandHandler>()
            .Handle(new HandleTelegramCallbackCommand { ChatId = chat, Data = data }));
        Assert.Equal("Чат не найден", (await press(100, "handled:999")).Notice);
        Assert.Equal("✔ Обработано", (await press(100, "handled:21")).Status);
        Assert.DoesNotContain((await Json(await _admin.GetAsync("/api/dialogs?handled=false"))).EnumerateArray(), d => d.GetProperty("chatId").GetInt64() == 21);

        await Json(await _admin.PostAsync("/api/dialogs/21/handled", null));
        Assert.DoesNotContain((await Json(await _admin.GetAsync("/api/dialogs?handled=false"))).EnumerateArray(), d => d.GetProperty("chatId").GetInt64() == 21);
    }

    // История диалога (#187): копится без дублей — из поля history и из последних сообщений — и уходит в LLM
    [Fact]
    public async Task History_StoredOnce_SentToLlm()
    {
        await Applied();
        await Import(Chat(11, "1", "RESPONSE", 101, Old, fromEmployer: false, text: "Готов выйти через две недели"));
        object Said(long messageId, string text, int hours, bool fromEmployer) => new { messageId, text, at = Old.AddHours(hours), fromEmployer };
        var chat = new
        {
            chatId = 11,
            vacancyId = "1",
            title = "C# 1",
            company = "Acme",
            state = "RESPONSE",
            messageId = 103,
            text = "И где вы живёте?",
            at = Old.AddHours(2),
            fromEmployer = true,
            history = new[] { Said(101, "Готов выйти через две недели", 0, false), Said(102, "Какая зарплата?", 1, true), Said(103, "И где вы живёте?", 2, true), Said(104, " ", 3, true) },
        };
        await Import(chat);
        await Import(chat, Chat(12, "2", "RESPONSE", 201, Old, fromEmployer: false, text: "Другой чат"));

        Assert.Equal([101, 102, 103], await factory.WithDbAsync(db => db.ChatMessages.Where(m => m.ChatId == 11).OrderBy(m => m.MessageId).Select(m => m.MessageId).ToListAsync()));

        factory.Llm.Configured = true;
        factory.Llm.Answers.Enqueue("""{"kind": "question", "summary": "зарплата и город", "reply": "[ожидания], [город]"}""");
        await InScope(sp => sp.GetRequiredService<AnalyzeDialogsCommandHandler>().Handle(new AnalyzeDialogsCommand()));

        var prompt = await factory.WithDbAsync(db => db.LlmCalls.Select(c => c.Prompt).SingleAsync());
        Assert.Contains("Кандидат: Готов выйти через две недели", prompt);
        Assert.Contains("Работодатель: Какая зарплата?", prompt);
        // Разбираемое сообщение — один раз, не повторяется в истории; чужих чатов нет
        Assert.DoesNotContain("Работодатель: И где вы живёте?", prompt);
        Assert.DoesNotContain("Другой чат", prompt);
    }

    // Подтверждённый ответ (#48): подтвердил — в списке для расширения, текст забирается один раз, итог виден в карточке
    [Fact]
    public async Task Reply_ApprovedClaimedReported()
    {
        await Applied();
        await Import(Chat(11, "1", "RESPONSE", 101, Old), Chat(12, "2", "RESPONSE", 201, Old));
        Task<HttpResponseMessage> Post(string path, object? body = null) => _admin.PostAsJsonAsync($"/api/dialogs/{path}", body ?? new { });
        async Task<int> Pending() => (await Json(await _admin.GetAsync("/api/dialogs/replies"))).GetArrayLength();
        Assert.Equal(0, await Pending());

        Assert.Equal(HttpStatusCode.NotFound, (await Post("99/reply", new { messageId = 1, text = "Да" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post("11/reply", new { messageId = 100, text = "Да" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post("11/reply", new { messageId = 101, text = "Удобно [время]" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("11/reply", new { messageId = 101, text = "" })).StatusCode);
        // Не подтверждено — забрать нечего
        Assert.Equal(HttpStatusCode.Conflict, (await Post("11/reply/claim", new { messageId = 101 })).StatusCode);

        await Json(await Post("11/reply", new { messageId = 101, text = "Да, 7 лет" }));
        await Json(await Post("12/reply", new { messageId = 201, text = "Отменю" }));
        Assert.Equal(2, await Pending());
        await Json(await Post("12/reply/cancel"));
        var pending = Assert.Single((await Json(await _admin.GetAsync("/api/dialogs/replies"))).EnumerateArray());
        Assert.Equal((11, 101), (pending.GetProperty("chatId").GetInt64(), pending.GetProperty("messageId").GetInt64()));

        // Два браузера одновременно: текст достаётся одному
        var claims = await Task.WhenAll(Post("11/reply/claim", new { messageId = 101 }), Post("11/reply/claim", new { messageId = 101 }));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], claims.Select(c => c.StatusCode).Order());
        Assert.Equal("Да, 7 лет", (await Json(claims.Single(c => c.IsSuccessStatusCode))).GetProperty("text").GetString());
        Assert.Equal(0, await Pending());

        var sent = await Json(await Post("11/reply/report", new { messageId = 101, sent = true }));
        Assert.Equal("Sent", sent.GetProperty("replyState").GetString());
        Assert.DoesNotContain((await Json(await _admin.GetAsync("/api/dialogs?handled=false"))).EnumerateArray(), d => d.GetProperty("chatId").GetInt64() == 11);
    }

    // Итог от расширения потерялся: ответ нашёлся в чате при синхронизации
    [Fact]
    public async Task Reply_ReportLost_FoundOnSync()
    {
        await Applied();
        await Import(Chat(11, "1", "RESPONSE", 101, Old));
        await Json(await _admin.PostAsJsonAsync("/api/dialogs/11/reply", new { messageId = 101, text = "Да, 7 лет" }));
        await Json(await _admin.PostAsJsonAsync("/api/dialogs/11/reply/claim", new { messageId = 101 }));
        await Import(Chat(11, "1", "RESPONSE", 102, Old.AddHours(1), fromEmployer: false, text: "Да, 7 лет"));

        var dialog = Assert.Single((await Json(await _admin.GetAsync("/api/dialogs"))).EnumerateArray());
        Assert.Equal("Sent", dialog.GetProperty("replyState").GetString());
    }
}
