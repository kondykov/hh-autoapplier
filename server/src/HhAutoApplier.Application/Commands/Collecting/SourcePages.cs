using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Commands.Collecting;

// Запросы страниц вакансий при сборе: паузы между ними и выбор источника
public class SourcePages(IOptions<CollectorOptions> options, TimeProvider clock)
{
    private readonly CollectorOptions _opt = options.Value;

    // Первый источник, у которого открылась страница вакансии; ни у одного — Unavailable, а если кто-то ответил ошибкой — TemporaryError.
    // Капча и отказы — SourceBlockedException: проход останавливается, отклик ждёт следующего
    public async Task<(VacancyPageState State, Vacancy? Card)> LoadAsync(IReadOnlyList<IVacancySource> sources, Vacancy vacancy, CancellationToken ct)
    {
        var missing = VacancyPageState.Unavailable;
        foreach (var source in sources)
        {
            var card = Vacancy.Create(vacancy.Id, "", "", vacancy.SearchName, clock.GetUtcNow());
            await PauseAsync(ct);
            var state = await source.LoadDetailsAsync(card, ct);
            if (state is VacancyPageState.Available or VacancyPageState.Archived or VacancyPageState.External)
                return (state, card);
            if (state == VacancyPageState.TemporaryError)
                missing = state;
        }

        return (missing, null);
    }

    public Task PauseAsync(CancellationToken ct) =>
        Task.Delay(Random.Shared.Next(_opt.DelayMinMs, Math.Max(_opt.DelayMinMs, _opt.DelayMaxMs) + 1), ct);
}
