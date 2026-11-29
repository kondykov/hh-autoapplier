using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Application.Queries.Notifications;
using HhAutoApplier.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OneOf;
using OneOf.Types;

namespace HhAutoApplier.Application.Commands.Notifications;

public record SetWebPushCommand(
    [Required, MaxLength(1024)] string Endpoint,
    [Required, MaxLength(87)] string PublicKey,
    [Required, MaxLength(22)] string AuthSecret);

[GenerateOneOf]
public partial class SetWebPushResult : OneOfBase<WebPushDeviceDto, ValidationError, ConflictError, ForbiddenError>;

public class SetWebPushCommandHandler(IAppDbContext db, ICurrentUser current, IOptions<WebPushOptions> settings)
    : ICommandHandler<SetWebPushCommand, SetWebPushResult>
{
    public async Task<SetWebPushResult> Handle(SetWebPushCommand command, CancellationToken ct = default)
    {
        if (current.ViaApiKey || current.Id is not { } userId)
            return new ForbiddenError("Подписка доступна после входа по паролю");

        if (!settings.Value.Configured)
            return new ConflictError("Уведомления браузера не настроены на сервере");

        var endpoint = WebPushEndpoint.Parse(command.Endpoint)?.AbsoluteUri;
        if (endpoint is null || endpoint.Length > 1024
            || !WebPushEndpoint.IsKey(command.PublicKey, 65, 4) || !WebPushEndpoint.IsKey(command.AuthSecret, 16))
            return new ValidationError("Браузер передал неподдерживаемую подписку");

        var existing = await db.WebPushSubscriptions.SingleOrDefaultAsync(s => s.Endpoint == endpoint, ct);
        if (existing is not null && existing.UserId != userId)
            return new ConflictError("Эта подписка связана с другим аккаунтом");

        var device = existing ?? new WebPushSubscription(userId, endpoint, command.PublicKey, command.AuthSecret);
        if (existing is null)
            db.WebPushSubscriptions.Add(device);
        else
            device.RefreshKeys(command.PublicKey, command.AuthSecret);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (existing is null)
        {
            var concurrent = await db.WebPushSubscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.Endpoint == endpoint, ct);
            if (concurrent is null)
                throw;
            if (concurrent.UserId != userId)
                return new ConflictError("Эта подписка связана с другим аккаунтом");
            device = concurrent;
        }

        return new WebPushDeviceDto(device.Id, WebPushEndpoint.Fingerprint(device.Endpoint));
    }
}

public record DisableWebPushCommand(Guid Id);

[GenerateOneOf]
public partial class DisableWebPushResult : OneOfBase<Success, ForbiddenError>;

public class DisableWebPushCommandHandler(IAppDbContext db, ICurrentUser current)
    : ICommandHandler<DisableWebPushCommand, DisableWebPushResult>
{
    public async Task<DisableWebPushResult> Handle(DisableWebPushCommand command, CancellationToken ct = default)
    {
        if (current.ViaApiKey || current.Id is not { } userId)
            return new ForbiddenError("Подписка доступна после входа по паролю");

        await db.WebPushSubscriptions.Where(s => s.Id == command.Id && s.UserId == userId).ExecuteDeleteAsync(ct);
        return new Success();
    }
}
