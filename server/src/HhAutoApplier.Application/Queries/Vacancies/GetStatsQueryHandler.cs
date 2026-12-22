using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Vacancies;

public class GetStatsQueryHandler(IAppDbContext db, ICurrentUser current) : IQueryHandler<GetStatsQuery, GetStatsResult>
{
    public async Task<GetStatsResult> Handle(GetStatsQuery query, CancellationToken ct = default)
    {
        var scope = OwnerScope.Resolve(current, query.UserId);
        if (scope.IsT1)
            return scope.AsT1;

        var owner = scope.AsT0;
        var applications = db.JobApplications.Where(a => a.UserId == owner && a.DuplicateOfVacancyId == null);
        if (query.Manual is { } manual)
            applications = applications.Where(a => a.Vacancy.Source != VacancySites.Hh == manual);

        var rows = await applications.GroupBy(a => a.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Status.ToString(), r => r.Count);
    }
}
