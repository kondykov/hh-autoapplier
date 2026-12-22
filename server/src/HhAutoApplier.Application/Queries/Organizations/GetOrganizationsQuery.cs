using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Organizations;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Organizations;

// Компании своих вакансий и собранные досье (#189): сначала с досье (свежие выше), потом — где вакансий больше
public record GetOrganizationsQuery
{
    [MaxLength(OrganizationProfile.MaxName)]
    public string? Q { get; init; }

    [Range(1, 500)]
    public int Take { get; init; } = 100;
}

public class GetOrganizationsQueryHandler(IAppDbContext db, ICurrentUser current, IOrganizationSearch search)
    : IQueryHandler<GetOrganizationsQuery, OrganizationsDto>
{
    public async Task<OrganizationsDto> Handle(GetOrganizationsQuery query, CancellationToken ct = default)
    {
        var companies = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == current.Id && a.Vacancy.Company != "")
            .GroupBy(a => a.Vacancy.Company)
            .Select(g => new { Name = g.Key, Vacancies = g.Count(), Applied = g.Count(a => a.AppliedAt != null), LastSeenAt = g.Max(a => a.Vacancy.LastSeenAt) })
            .ToListAsync(ct);
        var profiles = await db.OrganizationProfiles.AsNoTracking().Where(p => p.UserId == current.Id)
            .Select(p => new { p.Key, p.Name, p.ResearchedAt }).ToDictionaryAsync(p => p.Key, ct);

        // Написания, отличающиеся регистром и пробелами, — одна компания
        var items = companies.GroupBy(c => OrganizationProfile.KeyOf(c.Name))
            .ToDictionary(g => g.Key, g => new OrganizationItemDto(g.MaxBy(c => c.Vacancies)!.Name, g.Sum(c => c.Vacancies), g.Sum(c => c.Applied),
                g.Max(c => c.LastSeenAt), profiles.GetValueOrDefault(g.Key)?.ResearchedAt));
        foreach (var p in profiles.Values)
            items.TryAdd(p.Key, new OrganizationItemDto(p.Name, 0, 0, null, p.ResearchedAt));

        var words = OrganizationProfile.KeyOf(query.Q ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = items.Where(i => words.All(w => i.Key.Contains(w, StringComparison.Ordinal))).Select(i => i.Value)
            .OrderByDescending(i => i.ResearchedAt ?? DateTimeOffset.MinValue).ThenByDescending(i => i.Vacancies).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new OrganizationsDto(search.IsConfigured, search.Engine, search.Model, search.UsedToday, search.DailyLimit, found.Count, found.Take(query.Take).ToList());
    }
}
