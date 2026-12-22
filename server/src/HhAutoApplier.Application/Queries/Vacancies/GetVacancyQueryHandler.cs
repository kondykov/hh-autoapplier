using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Vacancies;

public class GetVacancyQueryHandler(
    IAppDbContext db,
    ICurrentUser current
) : IQueryHandler<GetVacancyQuery, GetVacancyResult>
{
    public async Task<GetVacancyResult> Handle(GetVacancyQuery query, CancellationToken ct = default)
    {
        var application = await db.Applications(current.Id).AsNoTracking().FirstOrDefaultAsync(a => a.VacancyId == query.VacancyId, ct);
        if (application is null)
            return new NotFoundError($"Вакансия {query.VacancyId} не найдена");
        var cards = await RegionalVacancyVariants.EnrichAsync(db, current.Id, [VacancyDto.From(application)], ct);
        return (await EmployerRejections.EnrichAsync(db, current.Id, cards, ct))[0];
    }
}
