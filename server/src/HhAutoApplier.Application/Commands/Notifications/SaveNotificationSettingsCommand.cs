using System.Globalization;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Queries.Notifications;
using HhAutoApplier.Domain;
using HhAutoApplier.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using OneOf;
using OneOf.Types;

namespace HhAutoApplier.Application.Commands.Notifications;

// События, которых нет в списке, не меняются; тихие часы заменяются целиком («ЧЧ:ММ» по Москве, null — выключить)
public record SaveNotificationSettingsCommand
{
    public IReadOnlyList<NotificationRuleDto> Events { get; init; } = [];

    public string? QuietFrom { get; init; }

    public string? QuietTo { get; init; }
}

[GenerateOneOf]
public partial class SaveNotificationSettingsResult : OneOfBase<Success, ValidationError, ForbiddenError>;

public class SaveNotificationSettingsCommandHandler(IAppDbContext db, ICurrentUser current)
    : ICommandHandler<SaveNotificationSettingsCommand, SaveNotificationSettingsResult>
{
    public async Task<SaveNotificationSettingsResult> Handle(SaveNotificationSettingsCommand command, CancellationToken ct = default)
    {
        if (current.ViaApiKey || current.Id is not { } userId)
            return new ForbiddenError("Настройки уведомлений меняются после входа по паролю");

        if (!TryTime(command.QuietFrom, out var from) || !TryTime(command.QuietTo, out var to))
            return new ValidationError("Время тихих часов — в виде ЧЧ:ММ");

        var settings = await db.NotificationSettings.FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (settings is null)
        {
            settings = NotificationSettings.Create(userId);
            db.NotificationSettings.Add(settings);
        }

        try
        {
            settings.Change([.. command.Events.Select(e => new NotificationRule { Kind = e.Kind, Telegram = e.Telegram, Push = e.Push })], from, to);
        }
        catch (DomainException e)
        {
            return new ValidationError(e.Message);
        }

        await db.SaveChangesAsync(ct);
        return new Success();
    }

    private static bool TryTime(string? text, out TimeOnly? time)
    {
        time = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!TimeOnly.TryParseExact(text, GetNotificationSettingsQueryHandler.TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            return false;
        time = parsed;
        return true;
    }
}
