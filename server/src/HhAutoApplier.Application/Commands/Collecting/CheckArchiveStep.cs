using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: вакансия могла уйти в архив, пока отклик ждал (#70). Вакансия общая — один запрос на всех пользователей.
// Экземпляр и контекст EF — на одну вакансию
public class CheckArchiveStep(
    IAppDbContext db,
    IOptions<CollectorOptions> options,
    TimeProvider clock,
    SourcePages pages,
    ILogger<CheckArchiveStep> logger
)
{
    // Незавершённые отклики, которые может закрыть уход вакансии в архив; New закрывает подтверждение карточки
    private static readonly VacancyStatus[] AwaitingStatuses =
        [VacancyStatus.Pending, VacancyStatus.Review, VacancyStatus.Questionnaire, VacancyStatus.Queued];

    // Кандидаты — только не встречавшиеся в выдаче дольше порога и не проверенные за это время:
    // сначала непроверенные, потом самые давние, поэтому следующий проход берёт другие вакансии
    public async Task<IReadOnlyList<string>> FindAsync(CollectionPass pass, CancellationToken ct)
    {
        var limit = options.Value.MaxArchiveChecks;
        // Источника сайта нет или он остановлен — проверить нечем, это не недоступность вакансии
        var working = pass.Working.Select(s => s.Key).ToList();
        if (limit <= 0 || working.Count == 0)
            return [];

        var due = clock.GetUtcNow() - CollectVacanciesCommandHandler.ArchiveCheckAfter;
        var awaiting = Awaiting(pass);
        return await db.Vacancies.AsNoTracking()
            .Where(v => working.Contains(v.Source) && v.LastSeenAt < due && (v.ArchiveCheckedAt == null || v.ArchiveCheckedAt < due) && awaiting.Any(a => a.VacancyId == v.Id))
            .OrderBy(v => v.ArchiveCheckedAt != null).ThenBy(v => v.ArchiveCheckedAt).ThenBy(v => v.LastSeenAt).ThenBy(v => v.Id)
            .Take(limit).Select(v => v.Id).ToListAsync(ct);
    }

    // false — результат не сохранён из-за параллельного изменения: оставшееся — в следующем проходе
    public async Task<bool> RunAsync(CollectionPass pass, string vacancyId, CancellationToken ct)
    {
        var applications = await Awaiting(pass).Where(a => a.VacancyId == vacancyId).ToListAsync(ct);
        if (applications.Count == 0)
            return true;

        var vacancy = applications[0].Vacancy;
        // Остановился уже после отбора
        if (pass.SourceOf(vacancy.Source) is not { } source)
            return true;

        var (state, _) = await pages.LoadAsync(source, vacancy, ct);
        // Отметки нет: о вакансии ничего не узнали, проверка повторится в следующем проходе
        if (state == VacancyPageState.TemporaryError)
        {
            logger.LogWarning("Сбор: страница вакансии {Vacancy} временно недоступна, проверка архива отложена", vacancy.Id);
            return true;
        }

        var now = clock.GetUtcNow();
        vacancy.MarkArchiveChecked(now);
        foreach (var application in applications)
        {
            if (state == VacancyPageState.Archived)
                application.CloseVacancyArchived(now);
            else if (state == VacancyPageState.External)
                application.CloseExternalResponse(now);
            else if (state == VacancyPageState.Unavailable)
                application.CloseVacancyUnavailable(now);
        }

        // Как при подтверждении: отправленный за время запроса отклик конфликтует по xmin и остаётся как есть
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: проверка архива вакансии {Vacancy} не сохранена", vacancy.Id);
            return false;
        }
    }

    private IQueryable<JobApplication> Awaiting(CollectionPass pass) =>
        db.ActiveApplications(pass.Blocked).Where(a => AwaitingStatuses.Contains(a.Status));
}
