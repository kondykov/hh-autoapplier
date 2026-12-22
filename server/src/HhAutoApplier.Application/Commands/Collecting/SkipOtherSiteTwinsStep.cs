using System.Text.RegularExpressions;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: одна вакансия на двух сайтах (#32). Узнаётся по работодателю и названию — тексты на сайтах разные.
// Отклик уже отправлен на одном — на другом не нужен; ждёт на обоих — остаётся hh.ru, его отправит расширение.
// Возвращённое человеком в очередь не трогаем. Конфликт с параллельным изменением повторится в следующем проходе
public partial class SkipOtherSiteTwinsStep(IAppDbContext db, TimeProvider clock, ILogger<SkipOtherSiteTwinsStep> logger)
{
    private static readonly VacancyStatus[] Awaiting = [VacancyStatus.Pending, VacancyStatus.Review, VacancyStatus.Questionnaire, VacancyStatus.Queued];

    private static readonly VacancyStatus[] Sent = [VacancyStatus.Applied, VacancyStatus.Invited, VacancyStatus.Interview, VacancyStatus.Rejected];

    public async Task RunAsync(CollectionPass pass, CancellationToken ct)
    {
        var users = await db.ActiveApplications(pass.Blocked).Where(a => a.Vacancy.Source != VacancySites.Hh && (Awaiting.Contains(a.Status) || Sent.Contains(a.Status)))
            .Select(a => a.UserId).Distinct().ToListAsync(ct);
        if (users.Count == 0)
            return;

        var rows = await db.JobApplications.AsNoTracking()
            .Where(a => users.Contains(a.UserId) && a.DuplicateOfVacancyId == null && (Awaiting.Contains(a.Status) || Sent.Contains(a.Status))
                && a.Vacancy.Company != "" && a.Vacancy.Title != "")
            .Select(a => new { a.Id, a.UserId, a.VacancyId, a.Status, a.Vacancy.Source, a.Vacancy.Company, a.Vacancy.Title })
            .ToListAsync(ct);

        // Кого убрать → какая вакансия его заменяет
        var skip = new Dictionary<int, (string VacancyId, bool Sent)>();
        foreach (var group in rows.GroupBy(r => (r.UserId, EmployerName.Key(r.Company), TitleKey(r.Title))).Where(g => g.Key.Item2 != "" && g.Key.Item3 != ""))
            foreach (var row in group.Where(r => Awaiting.Contains(r.Status)))
                if (group.FirstOrDefault(r => r.Source != row.Source && Sent.Contains(r.Status)) is { } sent)
                    skip[row.Id] = (sent.VacancyId, true);
                else if (row.Source != VacancySites.Hh && group.FirstOrDefault(r => r.Source == VacancySites.Hh) is { } onHh)
                    skip[row.Id] = (onHh.VacancyId, false);
        if (skip.Count == 0)
            return;

        var now = clock.GetUtcNow();
        var count = 0;
        foreach (var application in await db.JobApplications.Where(a => skip.Keys.Contains(a.Id)).ToListAsync(ct))
        {
            if (application.ConfirmedByUser || !Awaiting.Contains(application.Status))
                continue;

            if (skip[application.Id] is (var id, true))
                application.SkipRepost(id, now);
            else
                application.SkipSameOnHh(skip[application.Id].VacancyId, now);
            count++;
        }

        try
        {
            await db.SaveChangesAsync(ct);
            if (count > 0)
                logger.LogInformation("Сбор: вакансий, которые уже есть на другом сайте, убрано: {Count}", count);
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: повторы с других сайтов не убраны");
        }
    }

    private static readonly HashSet<string> Developer = ["dev", "developer", "программист"];

    // «C#/.NET-разработчик» и «C# / .NET Developer» — одно название: набор слов без порядка и знаков.
    // Вживую 2026-12-22: «.Net dev.» на Хабре и «.NET-разработчик» на hh.ru у одной компании
    public static string TitleKey(string title) =>
        string.Join(' ', Words().Matches(TextNormalizer.Normalize(title)).Select(m => m.Value.TrimEnd('.')).Where(w => w != "")
            .Select(w => Developer.Contains(w) ? "разработчик" : w).Distinct().Order(StringComparer.Ordinal));

    [GeneratedRegex(@"\.?[\p{L}\d][\p{L}\d.]*[#+]*")]
    private static partial Regex Words();
}
