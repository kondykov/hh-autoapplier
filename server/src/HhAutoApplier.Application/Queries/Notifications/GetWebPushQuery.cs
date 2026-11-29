using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Queries.Notifications;

public record WebPushDeviceDto(Guid Id, string Fingerprint);
public record WebPushSettingsDto(string? PublicKey, IReadOnlyList<WebPushDeviceDto> Devices);
public record GetWebPushQuery;

public class GetWebPushQueryHandler(IAppDbContext db, ICurrentUser current, IOptions<WebPushOptions> settings)
    : ICommandHandler<GetWebPushQuery, WebPushSettingsDto>
{
    public async Task<WebPushSettingsDto> Handle(GetWebPushQuery command, CancellationToken ct = default)
    {
        if (current.ViaApiKey || current.Id is not { } userId)
            return new(null, []);

        var devices = await db.WebPushSubscriptions.Where(s => s.UserId == userId)
            .Select(s => new { s.Id, s.Endpoint }).ToListAsync(ct);
        return new(settings.Value.Configured ? settings.Value.PublicKey : null,
            devices.Select(s => new WebPushDeviceDto(s.Id, WebPushEndpoint.Fingerprint(s.Endpoint))).ToList());
    }
}
