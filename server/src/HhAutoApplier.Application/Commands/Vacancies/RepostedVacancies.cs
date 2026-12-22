using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Vacancies;

// Повторная публикация (#158, первая часть): та же компания, название и описание (по хэшу, без учёта регистра и пробелов, #177), на которую у пользователя уже есть отправленный отклик.
// Регион и зарплата не сравниваются: работодатель перевыкладывает вакансию с другим id, а отклик у него уже есть.
// Такой отклик не идёт в очередь (экономит дневной лимит hh.ru), но остаётся в «Отсеянных»: «В очередь» вернёт его вручную
internal static class RepostedVacancies
{
    private static readonly VacancyStatus[] SentStatuses =
        [VacancyStatus.Applied, VacancyStatus.Invited, VacancyStatus.Interview, VacancyStatus.Rejected];

    // Ждущие отклика статусы: их закрывает отправка того же текста под другим id
    private static readonly VacancyStatus[] AwaitingStatuses =
        [VacancyStatus.New, VacancyStatus.Pending, VacancyStatus.Review, VacancyStatus.Questionnaire, VacancyStatus.Queued];

    // Только подтверждённая источником карточка с описанием: обрывок из импорта совпадает слишком часто
    public static bool Comparable(Vacancy vacancy) => !vacancy.Imported
        && !string.IsNullOrWhiteSpace(vacancy.Company) && !string.IsNullOrWhiteSpace(vacancy.Title)
        && vacancy.DescriptionHash is not null;

    // Новый отклик: уже отправленный на такую же вакансию — пропустить без оценки
    public static async Task<bool> SkipAsync(IAppDbContext db, JobApplication application, DateTimeOffset now, CancellationToken ct)
    {
        var vacancy = application.Vacancy;
        if (application.Status != VacancyStatus.New || !Comparable(vacancy))
            return false;

        var sent = await db.JobApplications
            .Where(other => other.UserId == application.UserId && other.VacancyId != vacancy.Id && SentStatuses.Contains(other.Status)
                && other.Vacancy.Company == vacancy.Company && other.Vacancy.Title == vacancy.Title
                && other.Vacancy.DescriptionHash == vacancy.DescriptionHash)
            .OrderBy(other => other.AppliedAt).Select(other => other.VacancyId).FirstOrDefaultAsync(ct);
        if (sent is null)
            return false;

        application.SkipRepost(sent, now);
        return true;
    }

    // Отклик отправлен: такие же вакансии того же пользователя, ещё ждущие отклика, из очереди убираются
    public static async Task<int> SkipTwinsAsync(IAppDbContext db, JobApplication sent, DateTimeOffset now, CancellationToken ct)
    {
        var vacancy = sent.Vacancy;
        if (!Comparable(vacancy))
            return 0;

        var twins = await db.JobApplications.Include(other => other.Vacancy)
            .Where(other => other.UserId == sent.UserId && other.VacancyId != vacancy.Id && AwaitingStatuses.Contains(other.Status)
                && other.DuplicateOfVacancyId == null && !other.Vacancy.Imported
                && other.Vacancy.Company == vacancy.Company && other.Vacancy.Title == vacancy.Title
                && other.Vacancy.DescriptionHash == vacancy.DescriptionHash)
            .ToListAsync(ct);
        foreach (var twin in twins)
            twin.SkipRepost(vacancy.Id, now);
        return twins.Count;
    }

    // Проход сбора: ждущие отклики, у которых уже есть отправленный двойник (появились до #158 или отправлены в обход очереди)
    public static async Task<int> SweepAsync(IAppDbContext db, IReadOnlyList<Guid> blocked, DateTimeOffset now, CancellationToken ct)
    {
        var found = await db.ActiveApplications(blocked)
            .Where(a => AwaitingStatuses.Contains(a.Status) && a.Status != VacancyStatus.New && a.DuplicateOfVacancyId == null
                && !a.Vacancy.Imported && a.Vacancy.DescriptionHash != null && a.Vacancy.Company != "" && a.Vacancy.Title != "")
            .Select(a => new
            {
                Application = a,
                Sent = db.JobApplications
                    .Where(other => other.UserId == a.UserId && other.VacancyId != a.VacancyId && SentStatuses.Contains(other.Status)
                        && other.Vacancy.Company == a.Vacancy.Company && other.Vacancy.Title == a.Vacancy.Title
                        && other.Vacancy.DescriptionHash == a.Vacancy.DescriptionHash)
                    .OrderBy(other => other.AppliedAt).Select(other => other.VacancyId).FirstOrDefault(),
            })
            .Where(pair => pair.Sent != null)
            .ToListAsync(ct);
        foreach (var pair in found)
            pair.Application.SkipRepost(pair.Sent!, now);
        return found.Count;
    }
}
