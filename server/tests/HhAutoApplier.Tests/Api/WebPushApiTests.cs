using System.Net;
using System.Net.Http.Json;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Application.Queries.Notifications;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Telegram;
using HhAutoApplier.Infrastructure.Persistence;
using HhAutoApplier.Infrastructure.WebPush;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Tests.Api;

[Collection(ApiCollection.Name)]
public sealed class WebPushApiTests(ApiFactory factory)
{
    private const string Api = "/api/web-push";
    private const string Fcm = "https://fcm.googleapis.com/fcm/send/";
    private static readonly string PublicKey = Base64([4, .. new byte[64]]);
    private static readonly string AuthSecret = Base64(new byte[16]);
    private static readonly WebPushOptions Settings = new()
    {
        PublicKey = PublicKey,
        PrivateKey = Base64(new byte[32]),
        Subject = "mailto:push@test.local",
    };

    [Fact]
    public async Task DevicesAreIsolatedAndCanBeDisabledIndependently()
    {
        await factory.ResetAsync();
        using var host = ConfiguredHost();
        using var owner = host.CreateDefaultClient(new LoginHandler(ApiFactory.AdminEmail, ApiFactory.AdminPassword), new CookieContainerHandler());
        const string email = "other-push@test.local";
        const string password = "push-user-password";
        (await owner.PostAsJsonAsync("/api/users", new { email, password, role = "User" })).EnsureSuccessStatusCode();
        using var other = host.CreateDefaultClient(new LoginHandler(email, password), new CookieContainerHandler());

        var first = await Subscribe(owner, Fcm + "first");
        var second = await Subscribe(owner, Fcm + "second");
        Assert.Equal(first.Id, (await Subscribe(owner, Fcm + "first")).Id);
        Assert.Empty((await other.GetFromJsonAsync<WebPushSettingsDto>(Api))!.Devices);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PutAsJsonAsync(Api + "/devices", Device(Fcm + "first"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync(Api + "/devices", Device("https://fcm.googleapis.com.example.org/fcm/send/test"))).StatusCode);
        (await other.DeleteAsync(Api + $"/devices/{first.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(2, (await owner.GetFromJsonAsync<WebPushSettingsDto>(Api))!.Devices.Count);

        var captcha = new { kind = "Captcha", message = "содержимое не включается в Web Push" };
        (await owner.PostAsJsonAsync("/api/events", captcha)).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("/api/events", captcha)).EnsureSuccessStatusCode();
        var before = await factory.WithDbAsync(db => db.WebPushDeliveries.ToListAsync());
        Assert.Equal(2, before.Count);

        (await owner.DeleteAsync(Api + $"/devices/{first.Id}")).EnsureSuccessStatusCode();
        Assert.Equal(second.Id, Assert.Single((await owner.GetFromJsonAsync<WebPushSettingsDto>(Api))!.Devices).Id);
        var remaining = await factory.WithDbAsync(db => db.WebPushDeliveries.ToListAsync());
        Assert.Equal(second.Id, Assert.Single(remaining).SubscriptionId);
        Assert.Equal(Notification.NoTelegram, (await factory.WithDbAsync(db => db.Notifications.SingleAsync())).Error);
    }

    [Fact]
    public async Task RetryAndExpiredSubscriptionDoNotAffectTelegram()
    {
        await factory.ResetAsync();
        factory.Telegram.Configured = true;
        using var host = ConfiguredHost();
        using var owner = host.CreateDefaultClient(new LoginHandler(ApiFactory.AdminEmail, ApiFactory.AdminPassword), new CookieContainerHandler());
        var device = await Subscribe(owner, Fcm + "will-expire");
        await LinkTelegram();
        (await owner.PostAsJsonAsync("/api/events", new { kind = "SignedOut", message = "личный текст" })).EnsureSuccessStatusCode();

        var settings = Options.Create(Settings);
        var provider = host.Services.GetRequiredService<IServiceScopeFactory>();
        var clock = new ManualClock { Now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.AddSeconds(5).ToUnixTimeMilliseconds()) };
        using var worker = new WebPushHostedService(provider, settings, clock, NullLogger<WebPushHostedService>.Instance);
        var transport = new FakeTransport(WebPushOutcome.Retry, WebPushOutcome.Expired);
        Assert.True(await factory.WithDbAsync(db => worker.DeliverNextAsync(db, transport, [], default)));
        Assert.False(await factory.WithDbAsync(db => worker.DeliverNextAsync(db, transport, [], default)));
        var retry = await factory.WithDbAsync(db => db.WebPushDeliveries.SingleAsync());
        Assert.Equal(1, retry.Attempts);
        Assert.Equal(clock.Now.AddMinutes(1), retry.NextAttemptAt);
        Assert.True((await factory.WithDbAsync(db => db.Notifications.SingleAsync())).Pending);
        Assert.Equal("/vacancies?status=Queued", Assert.Single(transport.Calls).Path);
        Assert.DoesNotContain("личный текст", transport.Calls[0].Body);

        clock.Now = clock.Now.AddMinutes(2);
        Assert.True(await factory.WithDbAsync(db => worker.DeliverNextAsync(db, transport, [], default)));
        Assert.False(await factory.WithDbAsync(db => db.WebPushSubscriptions.AnyAsync(s => s.Id == device.Id)));
        Assert.Empty(await factory.WithDbAsync(db => db.WebPushDeliveries.ToListAsync()));
        Assert.True((await factory.WithDbAsync(db => db.Notifications.SingleAsync())).Pending);
    }

    [Fact]
    public async Task DisablingDeviceDuringEnqueuePreservesTelegramAndOtherDevice()
    {
        await factory.ResetAsync();
        factory.Telegram.Configured = true;
        await LinkTelegram();
        var race = new RemoveSubscriptionBeforeEnqueue(factory);
        using var host = ConfiguredHost(race);
        using var owner = host.CreateDefaultClient(new LoginHandler(ApiFactory.AdminEmail, ApiFactory.AdminPassword), new CookieContainerHandler());
        var removed = await Subscribe(owner, Fcm + "removed-during-enqueue");
        var kept = await Subscribe(owner, Fcm + "stays-enabled");
        race.SubscriptionId = removed.Id;

        (await owner.PostAsJsonAsync("/api/events", new { kind = "Captcha" })).EnsureSuccessStatusCode();

        Assert.True(race.Removed);
        Assert.True((await factory.WithDbAsync(db => db.Notifications.SingleAsync())).Pending);
        Assert.Equal(kept.Id, (await factory.WithDbAsync(db => db.WebPushDeliveries.SingleAsync())).SubscriptionId);
    }

    private Task<int> LinkTelegram() => factory.WithDbAsync(async db =>
    {
        var id = await db.Users.Where(u => u.Email == ApiFactory.AdminEmail).Select(u => u.Id).SingleAsync();
        var chat = TelegramChat.Create(id);
        chat.IssueCode(DateTimeOffset.UtcNow);
        chat.Link(151, "push-test", DateTimeOffset.UtcNow);
        db.TelegramChats.Add(chat);
        return await db.SaveChangesAsync();
    });

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> ConfiguredHost(IInterceptor? interceptor = null) => factory.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(Options.Create(Settings));
            services.Remove(services.Single(service => service.ImplementationType == typeof(WebPushHostedService)));
            if (interceptor is not null)
                services.ConfigureDbContext<AppDbContext>(options => options.AddInterceptors(interceptor));
        }));

    private static async Task<WebPushDeviceDto> Subscribe(HttpClient client, string endpoint)
    {
        using var response = await client.PutAsJsonAsync(Api + "/devices", Device(endpoint));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<WebPushDeviceDto>())!;
    }

    private static object Device(string endpoint) => new { endpoint, publicKey = PublicKey, authSecret = AuthSecret };
    private static string Base64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RemoveSubscriptionBeforeEnqueue(ApiFactory factory) : SaveChangesInterceptor
    {
        public Guid SubscriptionId { get; set; }
        public bool Removed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!Removed && eventData.Context!.ChangeTracker.Entries<WebPushDelivery>()
                .Any(entry => entry.State == EntityState.Added && entry.Entity.SubscriptionId == SubscriptionId))
                Removed = await factory.WithDbAsync(db =>
                    db.WebPushSubscriptions.Where(s => s.Id == SubscriptionId).ExecuteDeleteAsync(ct)) == 1;
            return result;
        }
    }

    private sealed class FakeTransport(params WebPushOutcome[] results) : IWebPushTransport
    {
        public List<WebPushContent> Calls { get; } = [];

        public Task<WebPushOutcome> SendAsync(WebPushSubscription device, WebPushContent content, long notificationId,
            TimeSpan ttl, CancellationToken ct)
        {
            Calls.Add(content);
            return Task.FromResult(results[Calls.Count - 1]);
        }
    }
}
