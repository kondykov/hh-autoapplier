using System.Net;
using System.Net.Http.Json;
using HhAutoApplier.Application.Commands.Notifications;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Application.Queries.Notifications;
using HhAutoApplier.Domain;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Telegram;
using HhAutoApplier.Infrastructure.WebPush;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests.Api;

// Настройки уведомлений (#240): что куда приходит, звук и тихие часы
[Collection(ApiCollection.Name)]
public class NotificationSettingsApiTests(ApiFactory factory) : IAsyncLifetime
{
    private const string Url = "/api/notifications/settings";

    private readonly HttpClient _admin = factory.CreateApiClient();

    public async Task InitializeAsync()
    {
        await factory.ResetAsync();
        factory.Telegram.Configured = true;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static object Body(object[]? events = null, string? from = null, string? to = null) => new { events = events ?? [], quietFrom = from, quietTo = to };

    private static object Rule(string kind, string telegram, string push) => new { kind, telegram, push };

    private async Task Save(object body) => Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsJsonAsync(Url, body)).StatusCode);

    private Task<Guid> AdminId() => factory.WithDbAsync(db => db.Users.Where(u => u.Email == ApiFactory.AdminEmail).Select(u => u.Id).SingleAsync());

    private async Task<Guid> Link()
    {
        var id = await AdminId();
        await factory.WithDbAsync(db =>
        {
            var chat = TelegramChat.Create(id);
            chat.IssueCode(DateTimeOffset.UtcNow);
            chat.Link(151, "owner", DateTimeOffset.UtcNow);
            db.TelegramChats.Add(chat);
            return db.SaveChangesAsync();
        });
        return id;
    }

    private async Task<WebPushSubscription> Subscribe(Guid user)
    {
        var device = new WebPushSubscription(user, "https://fcm.googleapis.com/fcm/send/settings", "key", "secret");
        await factory.WithDbAsync(db =>
        {
            db.WebPushSubscriptions.Add(device);
            return db.SaveChangesAsync();
        });
        return device;
    }

    private Task<List<Notification>> Notifications() => factory.WithDbAsync(db =>
        db.Notifications.AsNoTracking().Include(n => n.WebPushDeliveries).OrderBy(n => n.Id).ToListAsync());

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    [Fact]
    public async Task Defaults_AsBefore_AndSavedValuesReturn()
    {
        var before = await Events();
        Assert.All(before.Values, e => Assert.Equal(NotificationMode.Sound, e.Telegram));
        Assert.Equal([NotificationKind.EmployerReply, NotificationKind.ExternalLink, NotificationKind.Review, NotificationKind.Captcha, NotificationKind.SignedOut],
            before.Values.Where(e => e.Push == NotificationMode.Sound).Select(e => e.Kind));

        await Save(Body([Rule("Review", "Silent", "Off")], "23:00", "08:30"));
        // Вид, которого нет в следующем сохранении, остаётся как был; тихие часы заменяются
        await Save(Body([Rule("Captcha", "Off", "Silent")]));
        var after = await Events();
        Assert.Equal((NotificationMode.Silent, NotificationMode.Off), (after[NotificationKind.Review].Telegram, after[NotificationKind.Review].Push));
        Assert.Equal((NotificationMode.Off, NotificationMode.Silent), (after[NotificationKind.Captcha].Telegram, after[NotificationKind.Captcha].Push));
        Assert.Null(await factory.WithDbAsync(db => db.NotificationSettings.Select(s => s.QuietFrom).SingleAsync()));
    }

    private async Task<Dictionary<NotificationKind, NotificationRuleDto>> Events()
    {
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
        {
            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        };
        return (await _admin.GetFromJsonAsync<NotificationSettingsDto>(Url, json))!.Events.ToDictionary(e => e.Kind);
    }

    [Fact]
    public async Task Access_AndValidation()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateTokenClient().GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.CreateTokenClient().PutAsJsonAsync(Url, Body())).StatusCode);
        foreach (var bad in new[]
        {
            Body(from: "23:00"), Body(from: "8 утра", to: "09:00"), Body(from: "09:00", to: "09:00"),
            Body([Rule("MissedDigest", "Off", "Off")]), Body([Rule("Unknown", "Off", "Off")]),
            Body([Rule("Review", "Off", "Off"), Rule("Review", "Sound", "Off")]), Body([Rule("Review", "7", "Off")]),
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PutAsJsonAsync(Url, bad)).StatusCode);

        // Обычному пользователю события администратора не показываются
        (await _admin.PostAsJsonAsync("/api/users", new { email = "user@test.local", password = "user-password-1", role = "User" })).EnsureSuccessStatusCode();
        var text = await factory.CreateLoggedInClient("user@test.local", "user-password-1").GetStringAsync(Url);
        Assert.Contains("Captcha", text);
        Assert.DoesNotContain("SourceBlocked", text);
    }

    [Fact]
    public async Task Disabled_NotWritten_OtherKindsStillCome()
    {
        var id = await Link();
        await Save(Body([Rule("Captcha", "Off", "Off"), Rule("Review", "Off", "Off")]));

        (await _admin.PostAsJsonAsync("/api/events", new { kind = "Captcha" })).EnsureSuccessStatusCode();
        (await _admin.PostAsJsonAsync("/api/events", new { kind = "SignedOut" })).EnsureSuccessStatusCode();

        Assert.Equal(NotificationKind.SignedOut, Assert.Single(await Notifications()).Kind);
        Assert.Empty(await InScope(sp => sp.GetRequiredService<Notifier>().RecipientsAsync(NotificationKind.Review)));
        Assert.Equal([id], await InScope(sp => sp.GetRequiredService<Notifier>().RecipientsAsync(NotificationKind.ExternalLink)));
    }

    [Fact]
    public async Task DisabledWhileWaitingForLink_NotResumed()
    {
        var id = await Link();
        var at = DateTimeOffset.UtcNow.AddMinutes(-10);
        await factory.WithDbAsync(db =>
        {
            foreach (var kind in new[] { NotificationKind.Review, NotificationKind.Captcha, NotificationKind.SignedOut })
            {
                var waiting = Notification.Create(id, kind, $"w:{kind}", "текст", at);
                for (var i = 0; i < Notification.MaxAttempts; i++)
                    waiting.MarkLinkFailed("нет связи", at);
                db.Notifications.Add(waiting);
            }

            return db.SaveChangesAsync();
        });
        await Save(Body([Rule("Review", "Off", "Off"), Rule("Captcha", "Off", "Off")]));

        var result = await InScope(sp => sp.GetRequiredService<ResumeWaitingNotificationsCommandHandler>()
            .Handle(new ResumeWaitingNotificationsCommand(DateTimeOffset.UtcNow)));

        Assert.Equal(new ResumeWaitingNotificationsResult(1, 0, 0), result);
        Assert.Equal(NotificationKind.SignedOut, Assert.Single(await Notifications(), n => n.Pending).Kind);
        Assert.DoesNotContain(await Notifications(), n => n.Waiting);
    }

    [Fact]
    public async Task Push_OnlyChosenKinds_SilentInQuietHours()
    {
        var id = await Link();
        var device = await Subscribe(id);
        await Save(Body([Rule("DailyLimit", "Off", "Sound"), Rule("Captcha", "Sound", "Off")], "23:00", "08:00"));
        var settings = Options.Create(new WebPushOptions
        {
            PublicKey = Encode([4, .. new byte[64]]),
            PrivateKey = Encode(new byte[32]),
            Subject = "mailto:push@test.local",
        });
        using var host = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton(settings);
            s.Remove(s.Single(x => x.ImplementationType == typeof(WebPushHostedService)));
        }));

        await using (var scope = host.Services.CreateAsyncScope())
        {
            var notifier = scope.ServiceProvider.GetRequiredService<Notifier>();
            Assert.True(await notifier.NotifyAsync(id, NotificationKind.Captcha, "c", "капча"));
            Assert.True(await notifier.NotifyAsync(id, NotificationKind.DailyLimit, "d", "лимит"));
        }

        var sent = await Notifications();
        Assert.Empty(sent[0].WebPushDeliveries);
        Assert.True(sent[0].Pending);
        // Только пуш: в Telegram не уйдёт
        Assert.Equal(device.Id, Assert.Single(sent[1].WebPushDeliveries).SubscriptionId);
        Assert.Equal((false, Notification.TelegramOff), (sent[1].Pending, sent[1].Error));

        // Доставка: ближайшие 23:30 по Москве — тихо, 12:00 — со звуком
        foreach (var (hourUtc, silent) in new[] { (20.5, true), (9.0, false) })
        {
            var now = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero).AddDays(1).AddHours(hourUtc);
            await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync(
                $"""UPDATE "Notifications" SET "CreatedAt" = {now.AddHours(-1)}"""));
            await factory.WithDbAsync(db => db.Database.ExecuteSqlAsync(
                $"""UPDATE "WebPushDeliveries" SET "NextAttemptAt" = {now.AddMinutes(-1)}, "SentAt" = NULL"""));
            var transport = new Transport();
            using var worker = new WebPushHostedService(host.Services.GetRequiredService<IServiceScopeFactory>(), settings, new Clock(now),
                NullLogger<WebPushHostedService>.Instance);
            Assert.True(await factory.WithDbAsync(db => worker.DeliverNextAsync(db, transport, [], default)));
            Assert.Equal(silent, transport.Sent!.Silent);
        }
    }

    // Пуш с путём, которого service worker не знает, молча пропал бы
    [Fact]
    public async Task PushPaths_KnownToServiceWorker()
    {
        var worker = await _admin.GetStringAsync("/push-events.js");
        Assert.All(NotificationSettings.Kinds, kind => Assert.Contains($"\"{WebPushContent.For(kind)!.Path}\"", worker));
    }

    [Theory]
    [InlineData("23:00", "08:00", "23:00", true)]
    [InlineData("23:00", "08:00", "03:00", true)]
    [InlineData("23:00", "08:00", "08:00", false)]
    [InlineData("13:00", "14:00", "13:59", true)]
    [InlineData("13:00", "14:00", "23:00", false)]
    public void QuietHours_AcrossMidnight(string from, string to, string now, bool quiet)
    {
        var settings = NotificationSettings.Create(Guid.NewGuid());
        settings.Change([], TimeOnly.Parse(from), TimeOnly.Parse(to));
        Assert.Equal(quiet, settings.IsQuiet(TimeOnly.Parse(now)));
    }

    [Fact]
    public void MissedDigest_TakesLouderModeOfItsKinds()
    {
        var settings = NotificationSettings.Create(Guid.NewGuid());
        NotificationRule Rule(NotificationKind kind, NotificationMode mode) => new() { Kind = kind, Telegram = mode };
        settings.Change([Rule(NotificationKind.Review, NotificationMode.Off), Rule(NotificationKind.Questionnaire, NotificationMode.Silent)], null, null);
        Assert.Equal(NotificationMode.Silent, settings.Telegram(NotificationKind.MissedDigest));
        Assert.Throws<DomainException>(() => settings.Change([Rule(NotificationKind.MissedDigest, NotificationMode.Off)], null, null));
    }

    private static string Encode(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Transport : IWebPushTransport
    {
        public WebPushContent? Sent { get; private set; }

        public Task<WebPushOutcome> SendAsync(WebPushSubscription device, WebPushContent content, long notificationId, TimeSpan ttl, CancellationToken ct)
        {
            Sent = content;
            return Task.FromResult(WebPushOutcome.Sent);
        }
    }
}
