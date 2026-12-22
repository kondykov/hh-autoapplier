using HhAutoApplier.Domain.Organizations;
using HhAutoApplier.Domain.Vacancies;

namespace HhAutoApplier.Application.Dtos;

// Engine — own или google; Model пуст, если её выбирает пользователь или маршрут. Configured = false — поиск не настроен, досье собрать нельзя. DailyLimit 0 — без ограничения. Total — компаний по запросу, Items — первые из них
public record OrganizationsDto(bool Configured, string Engine, string Model, int UsedToday, int DailyLimit, int Total, IReadOnlyList<OrganizationItemDto> Items);

// ResearchedAt null — досье ещё нет
public record OrganizationItemDto(string Name, int Vacancies, int Applied, DateTimeOffset? LastSeenAt, DateTimeOffset? ResearchedAt);

public record OrganizationDto(string Name, bool Configured, string Engine, OrganizationProfileDto? Profile, IReadOnlyList<OrganizationVacancyDto> Vacancies);

public record OrganizationVacancyDto(string Id, string Title, string Url, string Area, VacancyStatus Status);

public record OrganizationSourceDto(string Title, string Url);

public record OrganizationProfileDto(string Text, IReadOnlyList<OrganizationSourceDto> Sources, string SuggestionsHtml, string Model, DateTimeOffset ResearchedAt)
{
    public static OrganizationProfileDto From(OrganizationProfile p) =>
        new(p.Text, p.Sources.Select(s => new OrganizationSourceDto(s.Title, s.Url)).ToList(), p.SuggestionsHtml, p.Model, p.ResearchedAt);
}
