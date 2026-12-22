using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Organizations;

// Досье старше срока хранения (OrganizationProfile.Retention) удаляются. Результат — сколько удалено
public record PurgeOrganizationProfilesCommand;

public class PurgeOrganizationProfilesCommandHandler(IAppDbContext db, TimeProvider clock) : ICommandHandler<PurgeOrganizationProfilesCommand, int>
{
    public Task<int> Handle(PurgeOrganizationProfilesCommand command, CancellationToken ct = default)
    {
        var before = clock.GetUtcNow() - OrganizationProfile.Retention;
        return db.OrganizationProfiles.Where(p => p.ResearchedAt < before).ExecuteDeleteAsync(ct);
    }
}
