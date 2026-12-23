using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Notifications;
using HhAutoApplier.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Notifications;

// Запись уведомлений для доступных каналов. Общий ключ события защищает оба канала от повторов.
// Вызывать после сохранения своих изменений сценария: уведомление сохраняется отдельно
public class Notifier(IAppDbContext db, IUserService users, ITelegramBot bot,
    IOptions<WebPushOptions> webPush, TimeProvider clock, ILogger<Notifier> logger)
{
    // Кому событие есть куда прислать: канал подключён и не отключён для этого вида в настройках (#240)
    public async Task<List<Guid>> RecipientsAsync(NotificationKind kind, CancellationToken ct = default)
    {
        var telegram = bot.IsConfigured
            ? await db.TelegramChats.Where(chat => chat.ChatId != null).Select(chat => chat.UserId).ToListAsync(ct)
            : [];
        var push = webPush.Value.Configured && WebPushContent.For(kind) is not null
            ? await db.WebPushSubscriptions.Select(subscription => subscription.UserId).Distinct().ToListAsync(ct)
            : [];
        var settings = await db.NotificationSettings.AsNoTracking().ToDictionaryAsync(s => s.UserId, ct);
        NotificationSettings Of(Guid id) => settings.GetValueOrDefault(id) ?? NotificationSettings.Create(id);
        return [.. telegram.Where(id => Of(id).Telegram(kind) != NotificationMode.Off)
            .Union(push.Where(id => Of(id).Push(kind) != NotificationMode.Off))];
    }

    // Возвращает, записано ли уведомление
    public async Task<bool> NotifyAsync(Guid? userId, NotificationKind kind, string key, string text, string? vacancyId = null, CancellationToken ct = default)
    {
        if (userId is not { } id)
            return false;

        var settings = await db.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == id, ct) ?? NotificationSettings.Create(id);
        var linked = bot.IsConfigured && await db.TelegramChats.AnyAsync(c => c.UserId == id && c.ChatId != null, ct);
        var telegram = linked && settings.Telegram(kind) != NotificationMode.Off;
        var push = webPush.Value.Configured && WebPushContent.For(kind) is not null && settings.Push(kind) != NotificationMode.Off;
        if (!telegram && !push)
            return false;

        if ((await users.GetBlockedIdsAsync(ct)).Contains(id))
            return false;

        if (await db.Notifications.AnyAsync(n => n.UserId == id && n.Key == key, ct))
            return false;

        var createdAt = clock.GetUtcNow();
        for (var attempt = 0; ; attempt++)
        {
            // Если устройства изменились дважды во время записи, сохраняем Telegram даже без Push.
            var subscriptionIds = push && (attempt < 2 || !telegram)
                ? await db.WebPushSubscriptions.Where(s => s.UserId == id).Select(s => s.Id).ToListAsync(ct)
                : [];
            if (!telegram && subscriptionIds.Count == 0)
                return false;

            var notification = Notification.Create(id, kind, key, text, createdAt, vacancyId);
            if (!telegram)
                notification.Cancel(linked ? Notification.TelegramOff : Notification.NoTelegram);
            notification.AddWebPushDeliveries(subscriptionIds);
            db.Notifications.Add(notification);
            try
            {
                await db.SaveChangesAsync(ct);
                return true;
            }
            catch (DbUpdateException)
            {
                foreach (var entry in db.ChangeTracker.Entries().Where(x => ReferenceEquals(x.Entity, notification)
                    || notification.WebPushDeliveries.Any(d => ReferenceEquals(x.Entity, d))).ToList())
                    entry.State = EntityState.Detached;

                if (await db.Notifications.AnyAsync(n => n.UserId == id && n.Key == key, ct))
                    return false;
                if (attempt >= 2 || subscriptionIds.Count == 0
                    || await db.WebPushSubscriptions.CountAsync(s => subscriptionIds.Contains(s.Id), ct) == subscriptionIds.Count)
                    throw;

                logger.LogDebug("Подписки Web Push изменились во время записи уведомления, перечитываем адресатов");
            }
        }
    }

    // Сбои сервера — администраторам (незаблокированным, с доступным каналом)
    public async Task NotifyAdminsAsync(NotificationKind kind, string key, string text, CancellationToken ct = default)
    {
        if (!bot.IsConfigured && !webPush.Value.Configured)
            return;

        foreach (var admin in (await users.GetAllAsync(ct)).Where(u => u.Role == Roles.Admin && !u.Blocked))
            await NotifyAsync(admin.Id, kind, key, text, null, ct);
    }
}
