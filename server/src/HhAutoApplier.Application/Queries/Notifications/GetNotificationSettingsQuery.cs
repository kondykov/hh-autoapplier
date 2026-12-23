using System.Globalization;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OneOf;

namespace HhAutoApplier.Application.Queries.Notifications;

public record NotificationRuleDto(NotificationKind Kind, NotificationMode Telegram, NotificationMode Push);

// Telegram и Push — настроен ли канал на сервере; привязан ли чат и подписан ли браузер, отвечают их разделы.
// QuietFrom и QuietTo — «ЧЧ:ММ» по Москве, null — тихих часов нет
public record NotificationSettingsDto(bool Telegram, bool Push, IReadOnlyList<NotificationRuleDto> Events, string? QuietFrom, string? QuietTo);

public record GetNotificationSettingsQuery;

[GenerateOneOf]
public partial class GetNotificationSettingsResult : OneOfBase<NotificationSettingsDto, ForbiddenError>;

public class GetNotificationSettingsQueryHandler(IAppDbContext db, ICurrentUser current, ITelegramBot bot, IOptions<WebPushOptions> webPush)
    : IQueryHandler<GetNotificationSettingsQuery, GetNotificationSettingsResult>
{
    public const string TimeFormat = "HH:mm";

    // Приходят только администраторам — остальным в настройках не показываются
    private static readonly NotificationKind[] AdminKinds = [NotificationKind.LlmQuality, NotificationKind.SourceBlocked];

    public async Task<GetNotificationSettingsResult> Handle(GetNotificationSettingsQuery query, CancellationToken ct = default)
    {
        if (current.ViaApiKey || current.Id is not { } userId)
            return new ForbiddenError("Настройки уведомлений доступны после входа по паролю");

        var settings = await db.NotificationSettings.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId, ct)
            ?? NotificationSettings.Create(userId);
        return new NotificationSettingsDto(bot.IsConfigured, webPush.Value.Configured,
            [.. NotificationSettings.Kinds.Where(kind => current.IsAdmin || !AdminKinds.Contains(kind))
                .Select(kind => new NotificationRuleDto(kind, settings.Telegram(kind), settings.Push(kind)))],
            settings.QuietFrom?.ToString(TimeFormat, CultureInfo.InvariantCulture),
            settings.QuietTo?.ToString(TimeFormat, CultureInfo.InvariantCulture));
    }
}
