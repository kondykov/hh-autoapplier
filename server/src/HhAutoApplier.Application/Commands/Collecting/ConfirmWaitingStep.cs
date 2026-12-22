using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Vacancies;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: отклики на неподтверждённую импортную карточку ждут в New (ImportVacanciesCommandHandler). Источник подтверждает карточку
// по странице вакансии — и только тогда отклик оценивается правилами своего поиска; страница недоступна или вакансия в архиве — отклик в Skipped.
// Экземпляр и контекст EF — на одну вакансию
public class ConfirmWaitingStep(
    IAppDbContext db,
    ILlmClient llm,
    VacancyEvaluator evaluator,
    TimeProvider clock,
    SourcePages pages,
    ILogger<ConfirmWaitingStep> logger
)
{
    // Вакансии с ждущими откликами. Самые старые — первыми: и подтверждённые, и закрытые уходят из New,
    // поэтому очередь двигается и при лимите за проход
    public async Task<IReadOnlyList<WaitingVacancy>> FindAsync(CollectionPass pass, CancellationToken ct)
    {
        var waiting = await db.ActiveApplications(pass.Blocked).Where(a => a.Status == VacancyStatus.New)
            .Select(a => new { a.VacancyId, a.Vacancy.Imported, a.Vacancy.Source, a.CreatedAt, a.Id }).ToListAsync(ct);
        return waiting.GroupBy(a => new { a.VacancyId, a.Imported, a.Source }).OrderBy(g => g.Min(a => a.CreatedAt)).ThenBy(g => g.Min(a => a.Id))
            .Select(g => new WaitingVacancy(g.Key.VacancyId, g.Key.Imported, g.Key.Source)).ToList();
    }

    // false — результат не сохранён из-за параллельного изменения: оставшееся — в следующем проходе
    public async Task<bool> RunAsync(CollectionPass pass, WaitingVacancy waiting, CancellationToken ct)
    {
        // Страницу надо открыть, а нечем: лимит исчерпан, источника сайта нет (Hh:Enabled = false) или он остановлен — это не недоступность вакансии
        var source = pass.Confirmations > 0 ? pass.SourceOf(waiting.Source) : null;
        if (waiting.Imported && source is null && !pass.Archived.Contains(waiting.Id) && !pass.External.Contains(waiting.Id) && !pass.Unavailable.Contains(waiting.Id))
            return true;

        var applications = await db.ActiveApplications(pass.Blocked)
            .Where(a => a.VacancyId == waiting.Id && a.Status == VacancyStatus.New).ToListAsync(ct);
        if (applications.Count == 0)
            return true;

        var vacancy = applications[0].Vacancy;
        var state = pass.Archived.Contains(vacancy.Id) ? VacancyPageState.Archived
            : pass.External.Contains(vacancy.Id) ? VacancyPageState.External
            : vacancy.Imported && pass.Unavailable.Contains(vacancy.Id) ? VacancyPageState.Unavailable
            : VacancyPageState.Available;
        if (vacancy.Imported && state == VacancyPageState.Available)
        {
            if (source is null)
                return true;

            pass.Confirmations--;
            // Импортная карточка заменяется данными источника и у архивной вакансии: страница у неё та же, а текст клиента дальше идти не должен
            (state, var card) = await pages.LoadAsync(source, vacancy, ct);
            if (state == VacancyPageState.TemporaryError)
            {
                logger.LogWarning("Сбор: страница вакансии {Vacancy} временно недоступна, отклик ждёт", vacancy.Id);
                return true;
            }

            if (card is not null)
                vacancy.AcceptSourceCard(card);
        }

        var resumes = (await db.ResumesOf(applications).ToListAsync(ct)).ToLookup(r => r.UserId);
        var now = clock.GetUtcNow();
        foreach (var application in applications)
        {
            if (state == VacancyPageState.Archived)
                application.CloseVacancyArchived(now);
            else if (state == VacancyPageState.External)
                application.CloseExternalResponse(now);
            else if (state == VacancyPageState.Unavailable)
                application.MarkVacancyUnavailable(now);
            else if (!await RepostedVacancies.SkipAsync(db, application, now, ct)
                && !await RegionalVacancyDuplicates.GroupAsync(db, application, now, ct))
                application.Evaluate(evaluator, application.Rules, resumes[application.UserId], now, awaitLlm: llm.IsConfigured);
        }

        // Пока шёл запрос, отклик могли изменить (xmin): конфликт не должен стоить остальных результатов
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: подтверждение вакансии {Vacancy} не сохранено", vacancy.Id);
            return false;
        }
    }
}

public record WaitingVacancy(string Id, bool Imported, string Source);
