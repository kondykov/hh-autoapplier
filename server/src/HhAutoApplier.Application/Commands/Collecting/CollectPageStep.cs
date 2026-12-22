using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Vacancies;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Resumes;
using HhAutoApplier.Domain.Searches;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: одна страница выдачи одного поиска — новые карточки, подтверждение импортных, отклики и их оценка правилами.
// Экземпляр и контекст EF — на одну страницу
public class CollectPageStep(
    IAppDbContext db,
    ILlmClient llm,
    VacancyEvaluator evaluator,
    TimeProvider clock,
    SourcePages pages,
    CollectionProgress progress,
    ILogger<CollectPageStep> logger
)
{
    // Сколько новых откликов может пропасть при сбое: загрузка страницы выдачи занимает минуты
    private const int SaveEvery = 10;

    // More = false — листать этот поиск дальше незачем: выдача кончилась или страница не сохранилась. Total — сколько всего нашлось
    public async Task<(bool More, int? Total)> RunAsync(CollectionPass pass, IVacancySource source, SearchProfile search, int page, SearchPart? part,
        CancellationToken ct)
    {
        try
        {
            var result = await source.SearchAsync(search, page, part, ct);
            pass.External.UnionWith(result.External ?? []);
            return (await CollectAsync(pass, source, search, page, result.Vacancies, ct), result.Total);
        }
        catch (SourceBlockedException)
        {
            // Найденное до блокировки сохраняем, остальное — при следующем запуске
            await TrySaveAsync(search.Id, page, ct);
            throw;
        }
    }

    private async Task<bool> CollectAsync(CollectionPass pass, IVacancySource source, SearchProfile search, int page, IReadOnlyList<Vacancy> found,
        CancellationToken ct)
    {
        // Листаем до конца выдачи (пустая страница): hh.ru показывает часть новых вакансий с задержкой,
        // и они оказываются ниже уже известных — страница без новых не значит, что дальше их нет (#73)
        if (found.Count == 0)
            return false;

        pass.Seen += found.Count;

        // Вакансия общая: известную не загружаем заново. Новое — то, на что у владельца поиска ещё нет отклика
        var ids = found.Select(v => v.Id).ToList();
        var known = await db.Vacancies.Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, ct);

        // Запросов к источнику нет: карточка уже загружена. Отклик есть или нет — вакансия встретилась
        var seenAt = clock.GetUtcNow();
        foreach (var card in found)
            if (known.TryGetValue(card.Id, out var vacancy))
            {
                vacancy.MarkSeen(seenAt);
                vacancy.RefreshResponses(card);
            }

        await ConfirmImportedAsync(pass, source, found, known, ct);

        var applied = (await db.JobApplications.Where(a => a.UserId == search.UserId && ids.Contains(a.VacancyId))
            .Select(a => a.VacancyId).ToListAsync(ct)).ToHashSet();
        var fresh = found.DistinctBy(v => v.Id).Where(v => !applied.Contains(v.Id)).ToList();
        // Правки резюме во время долгого прохода видны со следующей страницы
        List<ResumeProfile> resumes = fresh.Count == 0 ? [] : await db.Resumes.AsNoTracking().Where(r => r.UserId == search.UserId).ToListAsync(ct);
        var unsavedFrom = pass.Added;
        foreach (var card in fresh)
        {
            Report(pass);
            if (pass.Added - unsavedFrom >= SaveEvery)
            {
                if (!await TrySaveAsync(search.Id, page, ct))
                    return false;

                unsavedFrom = pass.Added;
            }

            // Страницы на hh.ru у такой вакансии нет: карточка — с выдачи, отклик сразу закрывается с причиной (#94)
            if (!known.TryGetValue(card.Id, out var vacancy) && pass.External.Contains(card.Id))
                db.Vacancies.Add(vacancy = card);

            if (vacancy is null)
            {
                await pages.PauseAsync(ct);
                var state = await source.LoadDetailsAsync(card, ct);
                if (state is VacancyPageState.Unavailable or VacancyPageState.TemporaryError)
                    continue;

                if (state == VacancyPageState.Archived)
                    pass.Archived.Add(card.Id);
                else if (state == VacancyPageState.External)
                    pass.External.Add(card.Id);

                vacancy = card;
                db.Vacancies.Add(vacancy);
            }

            await ApplyAsync(pass, search, vacancy, resumes, ct);
        }

        // Импорт того же пользователя мог успеть создать тот же отклик (уникальный индекс): страницу пропускаем,
        // остальные поиски идут дальше; пропущенное найдётся при следующем сборе
        if (!await TrySaveAsync(search.Id, page, ct))
            return false;

        Report(pass);
        return true;
    }

    // Карточки из импорта источник подтверждает сам: данные клиента не идут дальше в чужие отклики и промпты.
    // Подробности не загрузились — карточка остаётся импортной; лимит исчерпан — подтвердится в следующих проходах
    private async Task ConfirmImportedAsync(CollectionPass pass, IVacancySource source, IReadOnlyList<Vacancy> found,
        Dictionary<string, Vacancy> known, CancellationToken ct)
    {
        var unconfirmed = found.DistinctBy(v => v.Id)
            .Where(v => known.TryGetValue(v.Id, out var k) && k.Imported && !pass.Unavailable.Contains(v.Id) && !pass.External.Contains(v.Id))
            .Take(Math.Max(pass.Confirmations, 0)).ToList();
        foreach (var card in unconfirmed)
        {
            pass.Confirmations--;
            await pages.PauseAsync(ct);
            // Временная ошибка: карточка остаётся импортной, отклик ждёт
            var state = await source.LoadDetailsAsync(card, ct);
            if (state is VacancyPageState.Available or VacancyPageState.Archived or VacancyPageState.External)
                known[card.Id].AcceptSourceCard(card);
            if (state == VacancyPageState.Archived)
                pass.Archived.Add(card.Id);
            else if (state == VacancyPageState.External)
                pass.External.Add(card.Id);
            else if (state == VacancyPageState.Unavailable)
                pass.Unavailable.Add(card.Id);
        }
    }

    // Новый отклик владельца поиска: архив, повтор и региональный дубль — без оценки, остальное оценивают правила поиска
    private async Task ApplyAsync(CollectionPass pass, SearchProfile search, Vacancy vacancy, List<ResumeProfile> resumes, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var application = JobApplication.Create(vacancy, search.UserId, now, search.Id);
        db.JobApplications.Add(application);
        pass.Added++;

        // Запись остаётся: иначе архивная карточка запрашивалась бы каждый проход
        if (pass.Archived.Contains(vacancy.Id))
        {
            application.CloseVacancyArchived(now);
            pass.Skipped++;
            return;
        }

        if (pass.External.Contains(vacancy.Id))
        {
            application.CloseExternalResponse(now);
            pass.Skipped++;
            return;
        }

        // Карточка из импорта не подтвердилась: отклик ждёт в New, его оценит ConfirmWaitingStep
        if (vacancy.Imported)
            return;

        if (!await RepostedVacancies.SkipAsync(db, application, now, ct)
            && !await RegionalVacancyDuplicates.GroupAsync(db, application, now, ct))
            application.Evaluate(evaluator, search.Rules, resumes, now, awaitLlm: llm.IsConfigured);
        if (application.Status is VacancyStatus.Queued or VacancyStatus.Pending)
            pass.Queued++;
        else
            pass.Skipped++;
    }

    private void Report(CollectionPass pass) => progress.Count(pass.Seen, pass.Added, pass.Queued, pass.Skipped);

    private async Task<bool> TrySaveAsync(int searchId, int page, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: страница {Page} поиска {Search} не сохранена", page, searchId);
            return false;
        }
    }
}
