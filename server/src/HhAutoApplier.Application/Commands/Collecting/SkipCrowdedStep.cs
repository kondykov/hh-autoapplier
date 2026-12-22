using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: ждущие отклики на вакансии, которые за это время набрали больше откликов, чем разрешает правило поиска (#97).
// Одобренное или возвращённое в очередь человеком не трогаем. Конфликт с параллельным изменением — до следующего прохода
public class SkipCrowdedStep(IAppDbContext db, TimeProvider clock, ILogger<SkipCrowdedStep> logger)
{
    private static readonly VacancyStatus[] AwaitingStatuses =
        [VacancyStatus.Pending, VacancyStatus.Review, VacancyStatus.Questionnaire, VacancyStatus.Queued];

    public async Task RunAsync(CollectionPass pass, CancellationToken ct)
    {
        var waiting = await db.ActiveApplications(pass.Blocked)
            .Where(a => AwaitingStatuses.Contains(a.Status) && a.Search!.Rules.MaxResponses > 0
                && (a.Vacancy.ResponsesNow ?? a.Vacancy.ResponsesAtCollect) > a.Search.Rules.MaxResponses)
            .ToListAsync(ct);
        var now = clock.GetUtcNow();
        var count = 0;
        foreach (var application in waiting.Where(a => !a.ConfirmedByUser))
            if (VacancyEvaluator.TooManyResponses(application.Vacancy, application.Rules) is { } reason)
            {
                application.SkipCrowded(reason, now);
                count++;
            }

        if (count == 0)
            return;

        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Сбор: убрано из очереди по числу откликов: {Count}", count);
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: отклики с большим числом откликов не убраны");
        }
    }
}
