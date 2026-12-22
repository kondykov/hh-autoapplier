using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Commands.Collecting;

// Запросы страниц вакансий при сборе: паузы между ними
public class SourcePages(IOptions<CollectorOptions> options, TimeProvider clock)
{
    private readonly CollectorOptions _opt = options.Value;

    // Страница вакансии у источника её сайта. Card — только если страница открылась.
    // Капча и отказы — SourceBlockedException: проход останавливается, отклик ждёт следующего
    public async Task<(VacancyPageState State, Vacancy? Card)> LoadAsync(IVacancySource source, Vacancy vacancy, CancellationToken ct)
    {
        var card = Vacancy.Create(vacancy.Id, "", "", vacancy.SearchName, clock.GetUtcNow(), source: vacancy.Source);
        await PauseAsync(ct);
        var state = await source.LoadDetailsAsync(card, ct);
        return (state, state is VacancyPageState.Available or VacancyPageState.Archived or VacancyPageState.External ? card : null);
    }

    public Task PauseAsync(CancellationToken ct) =>
        Task.Delay(Random.Shared.Next(_opt.DelayMinMs, Math.Max(_opt.DelayMinMs, _opt.DelayMaxMs) + 1), ct);
}
