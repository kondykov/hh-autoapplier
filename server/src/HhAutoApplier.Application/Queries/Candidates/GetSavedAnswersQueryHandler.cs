using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Candidates;

public class GetSavedAnswersQueryHandler(
    IAppDbContext db,
    TimeProvider clock,
    ICurrentUser current
) : IQueryHandler<GetSavedAnswersQuery, GetSavedAnswersResult>
{
    public async Task<GetSavedAnswersResult> Handle(GetSavedAnswersQuery query, CancellationToken ct = default)
    {
        var scope = OwnerScope.Resolve(current, query.UserId);
        if (scope.IsT1)
            return scope.AsT1;

        var owner = scope.AsT0;
        var answers = await db.SavedAnswers.AsNoTracking().Where(s => s.UserId == owner)
            .OrderByDescending(s => s.ConfirmedAt).ThenBy(s => s.Id).ToListAsync(ct);
        var now = clock.GetUtcNow();
        return answers.Select(a => SavedAnswerDto.From(a, now)).ToList();
    }
}
