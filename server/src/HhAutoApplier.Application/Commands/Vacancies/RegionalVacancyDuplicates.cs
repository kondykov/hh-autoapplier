using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Vacancies;

// Одна вакансия в разных городах — один отклик: первый найденный, остальные города видны в карточке (#143, #158).
// Группируем только подтверждённые карточки с удалёнкой или гибридом: снэпшот выдачи расширения не содержит полного описания.
internal static class RegionalVacancyDuplicates
{
    public static async Task<bool> GroupAsync(IAppDbContext db, JobApplication application, DateTimeOffset now, CancellationToken ct)
    {
        var vacancy = application.Vacancy;
        if (!vacancy.CanGroupRegions())
            return false;

        var key = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { vacancy.Company, vacancy.Title, vacancy.Description, vacancy.SalaryFrom, vacancy.SalaryTo, vacancy.SalaryCurrency })));
        // Формат — часть ключа: гибрид, отсеянный правилом формата, не должен закрыть собой удалённую вакансию.
        // У чисто удалённых ключ прежний — он уже сохранён в базе (#143)
        if (vacancy.WorkFormat != Vacancy.RemoteWorkFormat)
            key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}\n{vacancy.WorkFormat}")));
        // Другой сайт — другая группа: иначе вакансия Хабра закрыла бы собой отклик, который расширение отправит само (#32)
        if (vacancy.Source != VacancySites.Hh)
            key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{key}\n{vacancy.Source}")));
        var original = db.ChangeTracker.Entries<JobApplication>()
            .Select(entry => entry.Entity)
            .FirstOrDefault(candidate => candidate.UserId == application.UserId && candidate.VacancyId != vacancy.Id
                && candidate.RegionalGroupKey == key);
        original ??= await db.JobApplications.Include(candidate => candidate.Vacancy).FirstOrDefaultAsync(candidate => candidate.UserId == application.UserId
            && candidate.VacancyId != vacancy.Id && candidate.RegionalGroupKey == key, ct);
        original ??= await db.JobApplications.Include(candidate => candidate.Vacancy).Where(candidate => candidate.UserId == application.UserId
                && candidate.VacancyId != vacancy.Id && candidate.RegionalGroupKey == null
                && candidate.DuplicateOfVacancyId == null && candidate.Status != VacancyStatus.New
                && !candidate.Vacancy.Imported && candidate.Vacancy.Source == vacancy.Source && candidate.Vacancy.WorkFormat == vacancy.WorkFormat
                && candidate.Vacancy.Area != "" && candidate.Vacancy.Area.Trim() != ""
                && candidate.Vacancy.Company == vacancy.Company && candidate.Vacancy.Title == vacancy.Title
                && candidate.Vacancy.Description == vacancy.Description && candidate.Vacancy.SalaryFrom == vacancy.SalaryFrom
                && candidate.Vacancy.SalaryTo == vacancy.SalaryTo && candidate.Vacancy.SalaryCurrency == vacancy.SalaryCurrency)
            .OrderBy(candidate => candidate.CreatedAt).ThenBy(candidate => candidate.Id).FirstOrDefaultAsync(ct);

        if (original is null)
        {
            application.KeepAsRegionalOriginal(key);
            return false;
        }

        original.KeepAsRegionalOriginal(key);
        if (original.Vacancy.Area == vacancy.Area)
            return false;
        application.GroupRegionalDuplicate(original, now);
        return true;
    }
}
