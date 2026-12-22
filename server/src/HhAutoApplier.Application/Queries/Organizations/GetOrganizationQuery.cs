using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Organizations;

// Компания по названию: досье, если собрано, и свои вакансии. Неизвестная компания — не ошибка: досье можно собрать и о ней
public record GetOrganizationQuery
{
    [Required, MaxLength(OrganizationProfile.MaxName)]
    public string Name { get; init; } = "";
}

public class GetOrganizationQueryHandler(IAppDbContext db, ICurrentUser current, IOrganizationSearch search) : IQueryHandler<GetOrganizationQuery, OrganizationDto>
{
    private const int MaxVacancies = 50;

    public async Task<OrganizationDto> Handle(GetOrganizationQuery query, CancellationToken ct = default)
    {
        var key = OrganizationProfile.KeyOf(query.Name);
        var profile = await db.OrganizationProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.UserId == current.Id && p.Key == key, ct);
        var names = await db.CompanyNamesAsync(current.Id, key, ct);
        var vacancies = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == current.Id && names.Contains(a.Vacancy.Company))
            .OrderByDescending(a => a.Vacancy.LastSeenAt).Take(MaxVacancies)
            .Select(a => new OrganizationVacancyDto(a.VacancyId, a.Vacancy.Title, a.Vacancy.Url, a.Vacancy.Area, a.Status)).ToListAsync(ct);
        return new OrganizationDto(profile?.Name ?? names.FirstOrDefault() ?? query.Name.Trim(), search.IsConfigured, search.Engine,
            profile is null ? null : OrganizationProfileDto.From(profile), vacancies);
    }
}

public static class OrganizationNames
{
    // Написания компании в своих вакансиях с тем же ключом. Ключ считается в коде: ToUpperInvariant и upper() базы расходятся
    public static async Task<List<string>> CompanyNamesAsync(this IAppDbContext db, Guid? userId, string key, CancellationToken ct) =>
        (await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId).Select(a => a.Vacancy.Company).Distinct().ToListAsync(ct))
        .Where(name => OrganizationProfile.KeyOf(name) == key).ToList();
}
