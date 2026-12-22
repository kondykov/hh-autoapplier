using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Candidates;

public class GetCandidateProfileQueryHandler(
    IAppDbContext db,
    ICurrentUser current
) : IQueryHandler<GetCandidateProfileQuery, GetCandidateProfileResult>
{
    public async Task<GetCandidateProfileResult> Handle(GetCandidateProfileQuery query, CancellationToken ct = default)
    {
        var scope = OwnerScope.Resolve(current, query.UserId);
        if (scope.IsT1)
            return scope.AsT1;

        var owner = scope.AsT0;
        return await db.CandidateProfiles.AsNoTracking().Where(p => p.UserId == owner)
            .Select(CandidateProfileDto.Projection).FirstOrDefaultAsync(ct) ?? new CandidateProfileDto(null, [], null, null);
    }
}
