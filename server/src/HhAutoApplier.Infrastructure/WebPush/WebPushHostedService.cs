using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Infrastructure.WebPush;

internal sealed class WebPushHostedService(
    IServiceScopeFactory scopes, IOptions<WebPushOptions> settings, TimeProvider clock,
    ILogger<WebPushHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (!settings.Value.Configured)
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
        while (await timer.WaitForNextTickAsync(stop))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var blocked = await services.GetRequiredService<IUserService>().GetBlockedIdsAsync(stop);
                var transport = services.GetRequiredService<IWebPushTransport>();
                var db = services.GetRequiredService<AppDbContext>();
                for (var i = 0; i < 20 && await DeliverNextAsync(db, transport, blocked, stop); i++) { }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                // Исключение транспорта может содержать адрес подписки.
                logger.LogWarning("Web Push: проход доставки прерван ({Type})", e.GetType().Name);
            }
        }
    }

    internal async Task<bool> DeliverNextAsync(AppDbContext db, IWebPushTransport transport, IReadOnlyList<Guid> blocked, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Отключение устройства и доставка сериализованы одной блокировкой. Другой обработчик берёт следующее устройство.
        var devices = await db.WebPushSubscriptions.FromSql($"""
            SELECT s.* FROM "WebPushDeliveries" d
            JOIN "WebPushSubscriptions" s ON s."Id" = d."SubscriptionId"
            WHERE d."NextAttemptAt" <= {now}
            ORDER BY d."NextAttemptAt", d."NotificationId", d."SubscriptionId"
            LIMIT 1 FOR UPDATE OF s SKIP LOCKED
            """).AsNoTracking().ToListAsync(ct);
        if (devices.Count == 0)
            return false;

        var device = devices[0];
        var delivery = await db.WebPushDeliveries.Where(d => d.SubscriptionId == device.Id && d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt).ThenBy(d => d.NotificationId).FirstAsync(ct);
        var notification = await db.Notifications.AsNoTracking().SingleAsync(n => n.Id == delivery.NotificationId, ct);
        var preferences = await db.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == notification.UserId, ct)
            ?? NotificationSettings.Create(notification.UserId);
        var mode = preferences.Push(notification.Kind);
        var expiresAt = notification.CreatedAt + Notification.MaxWait;
        if (now >= expiresAt)
            delivery.Cancel(Notification.Expired);
        else if (mode == NotificationMode.Off || blocked.Contains(notification.UserId) || device.UserId != notification.UserId
            || WebPushContent.For(notification.Kind) is not { } content)
            delivery.Cancel("доставка отключена");
        else
        {
            var outcome = await transport.SendAsync(device,
                content with { Silent = mode == NotificationMode.Silent || preferences.IsQuiet(MoscowTime.TimeOfDay(now)) }, notification.Id, expiresAt - now, ct);
            switch (outcome)
            {
                case WebPushOutcome.Sent:
                    delivery.MarkSent(clock.GetUtcNow());
                    break;
                case WebPushOutcome.Expired:
                    // Удаление устройства каскадом убирает все оставшиеся доставки.
                    await db.WebPushSubscriptions.Where(s => s.Id == device.Id).ExecuteDeleteAsync(ct);
                    break;
                case WebPushOutcome.Retry:
                    delivery.MarkFailed("временная ошибка доставки", clock.GetUtcNow(), expiresAt, retry: true);
                    break;
                default:
                    delivery.MarkFailed("сервис Push отклонил уведомление", clock.GetUtcNow(), expiresAt, retry: false);
                    break;
            }
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }
}
