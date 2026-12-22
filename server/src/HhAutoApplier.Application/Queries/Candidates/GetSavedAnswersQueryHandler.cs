using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Candidates;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Candidates;

public class GetSavedAnswersQueryHandler(
    IAppDbContext db,
    IExtractor<SavedAnswer, SavedAnswerDto> extractor,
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
        return answers.Select(extractor.Extract).ToList();
    }
}
