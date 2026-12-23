using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using HhAutoApplier.Application;
using HhAutoApplier.Application.Telegram;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Telegram;
using HhAutoApplier.Infrastructure.Telegram;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests.Api;

// Приём обновлений (#145): эндпоинт webhook и оба режима TelegramHostedService поверх поддельного Bot API
[Collection(ApiCollection.Name)]
public class TelegramWebhookTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Url = "https://bot.example.org/api/telegram/webhook";

    private const string Secret = "webhook-secret-0123456789";

    private const string SecretHeader = "X-Telegram-Bot-Api-Secret-Token";

    // Сообщение незнакомца: бот отвечает подсказкой, как привязать чат
    private static string Message(int id, long chat = 900) => JsonSerializer.Serialize(new
    {
        update_id = id,
        message = new
        {
            message_id = 5,
            date = 1_766_400_000,
            text = "/menu",
            chat = new { id = chat, type = "private" },
            from = new { id = chat, is_bot = false, first_name = "A", username = "stranger" },
        },
    });

    private TelegramOptions ServerOptions => factory.Services.GetRequiredService<IOptions<TelegramOptions>>().Value;

    public Task InitializeAsync() => factory.ResetAsync();

    public Task DisposeAsync()
    {
        // Настройки сервера общие для всех тестов коллекции
        (ServerOptions.Mode, ServerOptions.BotToken, ServerOptions.WebhookUrl, ServerOptions.WebhookSecret) = (TelegramMode.Polling, null, null, null);
        return Task.CompletedTask;
    }

    private static TelegramOptions Options(TelegramMode mode, string? url = Url, string? secret = Secret) =>
        new() { Mode = mode, BotToken = "123456:test-token", WebhookUrl = url, WebhookSecret = secret, PollTimeoutSeconds = 1 };

    private async Task<HttpStatusCode> Post(string body, string? secret)
    {
        // Без входа и ключа, как Telegram
        using var client = factory.CreateDefaultClient(new Uri("http://localhost"));
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/telegram/webhook") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (secret is not null)
            request.Headers.Add(SecretHeader, secret);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Endpoint_ChecksSecret_AndQueuesUpdateOnce()
    {
        Assert.Equal(HttpStatusCode.NotFound, await Post(Message(1), Secret));

        var options = Options(TelegramMode.Webhook);
        (ServerOptions.Mode, ServerOptions.BotToken, ServerOptions.WebhookUrl, ServerOptions.WebhookSecret) = (options.Mode, options.BotToken, options.WebhookUrl, options.WebhookSecret);

        Assert.Equal(HttpStatusCode.Unauthorized, await Post(Message(1), null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Post(Message(1), "wrong-secret-0123456789"));
        Assert.Equal(HttpStatusCode.OK, await Post(Message(2), Secret));
        // Повтор того же обновления и мусор — 200, чтобы Telegram не слал их снова
        Assert.Equal(HttpStatusCode.OK, await Post(Message(2), Secret));
        Assert.Equal(HttpStatusCode.OK, await Post("не json", Secret));
        Assert.Equal(HttpStatusCode.OK, await Post(Message(3), Secret));

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ids = new List<int>();
        await foreach (var update in factory.Services.GetRequiredService<TelegramWebhook>().ReadAllAsync(stop.Token))
        {
            ids.Add(update.Id);
            if (update.Id == 3)
                break;
        }

        Assert.Equal([2, 3], ids);
    }

    [Fact]
    public void FullQueue_AsksToRepeat()
    {
        var webhook = Webhook(Options(TelegramMode.Webhook));
        for (var id = 1; id <= 1000; id++)
            Assert.True(webhook.TryAccept(Message(id)));

        Assert.False(webhook.TryAccept(Message(1001)));
    }

    [Fact]
    public async Task Webhook_SetsAddress_AndAnswersLikePolling()
    {
        var webhookApi = new FakeBotApi();
        var options = Options(TelegramMode.Webhook);
        var webhook = Webhook(options);
        await using (await RunAsync(webhookApi, options, webhook))
        {
            var set = await webhookApi.WaitAsync("setWebhook");
            Assert.Equal(Url, set.GetProperty("url").GetString());
            Assert.Equal(Secret, set.GetProperty("secret_token").GetString());
            Assert.Equal(["message", "callback_query"], set.GetProperty("allowed_updates").EnumerateArray().Select(x => x.GetString()));

            Assert.True(webhook.TryAccept(Message(10)));
            await webhookApi.WaitAsync("sendMessage");
        }

        Assert.DoesNotContain(webhookApi.Calls, c => c.Method is "getUpdates" or "deleteWebhook");

        // Незнакомцу бот отвечает не чаще раза в минуту — для второго режима учёт сбрасывается
        factory.Services.GetRequiredService<BotStrangerThrottle>().Clear();
        var pollingApi = new FakeBotApi { Updates = Message(10) };
        options = Options(TelegramMode.Polling);
        await using (await RunAsync(pollingApi, options, Webhook(options)))
            await pollingApi.WaitAsync("sendMessage");

        var methods = pollingApi.Calls.Select(c => c.Method).ToList();
        Assert.DoesNotContain("setWebhook", methods);
        Assert.InRange(methods.IndexOf("deleteWebhook"), 0, methods.IndexOf("getUpdates") - 1);
        Assert.Equal(Sent(webhookApi), Sent(pollingApi));
    }

    [Fact]
    public async Task BrokenWebhookSettings_FallBackToPolling()
    {
        var api = new FakeBotApi();
        var options = Options(TelegramMode.Webhook, secret: null);
        await using (await RunAsync(api, options, Webhook(options)))
            await api.WaitAsync("getUpdates");

        Assert.Contains(api.Calls, c => c.Method == "deleteWebhook");
        Assert.DoesNotContain(api.Calls, c => c.Method == "setWebhook");
    }

    // #240: режим события действует при отправке — без звука, со звуком и «не присылать» для уже записанного
    [Fact]
    public async Task Notifications_FollowSettingsOnSend()
    {
        await factory.WithDbAsync(async db =>
        {
            var id = await db.Users.Where(u => u.Email == ApiFactory.AdminEmail).Select(u => u.Id).SingleAsync();
            var chat = TelegramChat.Create(id);
            chat.IssueCode(DateTimeOffset.UtcNow);
            chat.Link(151, "owner", DateTimeOffset.UtcNow);
            db.TelegramChats.Add(chat);
            var settings = NotificationSettings.Create(id);
            settings.Change([new() { Kind = NotificationKind.Captcha, Telegram = NotificationMode.Off },
                new() { Kind = NotificationKind.DailyLimit, Telegram = NotificationMode.Silent },
                new() { Kind = NotificationKind.Review, Telegram = NotificationMode.Silent }], null, null);
            db.NotificationSettings.Add(settings);
            foreach (var kind in new[] { NotificationKind.Captcha, NotificationKind.DailyLimit, NotificationKind.Review, NotificationKind.SignedOut })
                db.Notifications.Add(Notification.Create(id, kind, $"{kind}", $"{kind}", DateTimeOffset.UtcNow));
            return await db.SaveChangesAsync();
        });

        var api = new FakeBotApi();
        var options = Options(TelegramMode.Polling);
        await using (await RunAsync(api, options, Webhook(options)))
            for (var i = 0; i < 200 && await factory.WithDbAsync(db => db.Notifications.AnyAsync(n => n.SentAt == null && n.Error == null)); i++)
                await Task.Delay(50);

        var sent = api.Calls.Where(c => c.Method == "sendMessage").ToDictionary(c => c.Body.GetProperty("text").GetString()!,
            c => c.Body.TryGetProperty("disable_notification", out var silent) && silent.GetBoolean());
        Assert.Equal(new Dictionary<string, bool> { ["DailyLimit"] = true, ["🔔 Новое\nReview"] = true, ["SignedOut"] = false }, sent);
        Assert.Equal(Notification.TelegramOff, await factory.WithDbAsync(db =>
            db.Notifications.Where(n => n.Kind == NotificationKind.Captcha).Select(n => n.Error).SingleAsync()));
    }

    [Theory]
    [InlineData(Url, Secret, true)]
    [InlineData("https://bot.example.org:8443/api/telegram/webhook", Secret, true)]
    [InlineData("http://bot.example.org/api/telegram/webhook", Secret, false)]
    [InlineData("https://bot.example.org:8080/api/telegram/webhook", Secret, false)]
    [InlineData("https://bot.example.org/", Secret, false)]
    [InlineData("", Secret, false)]
    [InlineData(Url, "", false)]
    [InlineData(Url, "short", false)]
    [InlineData(Url, "secret with spaces 0123", false)]
    public void Settings_AreValidated(string url, string secret, bool valid)
    {
        var options = Options(TelegramMode.Webhook, url, secret);

        Assert.Equal(valid, options.UseWebhook);
        Assert.Equal(valid, options.WebhookProblem() is null);
    }

    private static List<string> Sent(FakeBotApi api) => api.Calls.Where(c => c.Method == "sendMessage").Select(c => c.Body.ToString()).ToList();

    private static TelegramWebhook Webhook(TelegramOptions options) =>
        new(Microsoft.Extensions.Options.Options.Create(options), NullLogger<TelegramWebhook>.Instance);

    private async Task<Running> RunAsync(FakeBotApi api, TelegramOptions options, TelegramWebhook webhook)
    {
        var wrapped = Microsoft.Extensions.Options.Options.Create(options);
        var service = new TelegramHostedService(new TelegramBot(wrapped, api, NullLogger<TelegramBot>.Instance), webhook,
            factory.Services.GetRequiredService<IServiceScopeFactory>(), wrapped, Microsoft.Extensions.Options.Options.Create(new StageOptions()),
            TimeProvider.System, NullLogger<TelegramHostedService>.Instance);
        await service.StartAsync(CancellationToken.None);
        return new Running(service);
    }

    private sealed class Running(TelegramHostedService service) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    // Bot API в памяти: запоминает вызовы; getUpdates один раз отдаёт Updates, дальше — пусто
    private sealed class FakeBotApi : HttpMessageHandler, IHttpClientFactory
    {
        private int _polls;

        public ConcurrentQueue<(string Method, JsonElement Body)> Calls { get; } = new();

        public string? Updates { get; init; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        public async Task<JsonElement> WaitAsync(string method)
        {
            for (var i = 0; i < 200; i++)
            {
                if (Calls.FirstOrDefault(c => c.Method == method) is { Method: not null } call)
                    return call.Body;
                await Task.Delay(50);
            }

            throw new TimeoutException($"{method} не вызван; были: {string.Join(", ", Calls.Select(c => c.Method))}");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var method = request.RequestUri!.Segments[^1];
            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
            Calls.Enqueue((method, JsonSerializer.Deserialize<JsonElement>(body == "" ? "{}" : body)));
            if (method == "getUpdates" && Interlocked.Increment(ref _polls) > 1)
                await Task.Delay(100, ct);

            var result = method switch
            {
                "getUpdates" => _polls == 1 && Updates is not null ? $"[{Updates}]" : "[]",
                "sendMessage" => """{"message_id":77,"date":1766400000,"chat":{"id":900,"type":"private"},"text":"x"}""",
                _ => "true",
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"ok":true,"result":{{result}}}""", Encoding.UTF8, "application/json"),
            };
        }
    }
}
