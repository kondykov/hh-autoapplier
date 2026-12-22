using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Dialogs;
using HhAutoApplier.Domain.Services;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Vacancies;

// История отказов работодателя на карточке вакансии (#91). Отдельной таблицы нет: отказы уже лежат в откликах (Rejected)
// и сообщениях работодателей. Только справка — ни в чёрный список, ни в отсев работодатель не попадает
internal static class EmployerRejections
{
    public const int MaxItems = 10;

    private sealed record Rejection(string Employer, EmployerRejectionDto Item);

    public static async Task<List<VacancyDto>> EnrichAsync(IAppDbContext db, Guid? owner, List<VacancyDto> items, CancellationToken ct)
    {
        if (items.Count == 0)
            return items;

        var employers = (await LoadAsync(db, owner, ct)).ToLookup(r => r.Employer, r => r.Item);
        return items.Select(item =>
        {
            // Отказ по самой вакансии уже виден в её статусе
            var others = employers[EmployerName.Key(item.Company)].Where(r => r.VacancyId != item.Id).OrderByDescending(r => r.At).ToList();
            return others.Count == 0 ? item
                : item with { EmployerRejections = new EmployerRejectionsDto(others.Count, others[0].At, others.Take(MaxItems).ToList()) };
        }).ToList();
    }

    private static async Task<List<Rejection>> LoadAsync(IAppDbContext db, Guid? owner, CancellationToken ct)
    {
        var messages = await db.EmployerMessages.AsNoTracking()
            .Where(m => m.UserId == owner && (m.HhState == EmployerMessage.Rejected || m.Kind == DialogKind.Rejection || m.RejectedAt != null))
            .Select(m => new { m.VacancyId, m.Title, m.Company, At = m.RejectedAt ?? m.At, Discard = m.HhState == EmployerMessage.Rejected })
            .ToListAsync(ct);
        var chatVacancies = messages.Select(m => m.VacancyId).OfType<string>().Distinct().ToList();
        var applications = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId == owner && (a.Status == VacancyStatus.Rejected || chatVacancies.Contains(a.VacancyId)))
            .Select(a => new { a.VacancyId, a.Vacancy.Title, a.Vacancy.Company, a.Vacancy.Url, a.ResumeProfile, a.Status, a.History, a.AppliedAt, a.CreatedAt })
            .ToListAsync(ct);

        // По вакансии мог быть не один чат (отклики с разных резюме): для истории это один отказ, последний
        var chats = messages.Where(m => m.VacancyId is not null).GroupBy(m => m.VacancyId!)
            .ToDictionary(g => g.Key, g => (At: g.Max(m => m.At), Discard: g.Any(m => m.Discard)));
        var found = applications.Select(a =>
        {
            var chat = chats.TryGetValue(a.VacancyId, out var c) ? c : ((DateTimeOffset At, bool Discard)?)null;
            // Дата сообщения точнее: в историю отклика попадает время сбора чатов. У старых откликов истории нет
            var at = chat?.At ?? a.History.LastOrDefault(e => e.To == VacancyStatus.Rejected)?.At ?? a.AppliedAt ?? a.CreatedAt;
            var kind = a.Status == VacancyStatus.Rejected || chat?.Discard == true ? RejectionKind.Discard : RejectionKind.Chat;
            return new Rejection(EmployerName.Key(a.Company), new EmployerRejectionDto(a.VacancyId, a.Title, a.Url, a.ResumeProfile, kind, at));
        }).ToList();

        // Откликались в обход системы: есть только чат
        var known = applications.Select(a => a.VacancyId).ToHashSet();
        found.AddRange(messages.Where(m => m.VacancyId is null || known.Add(m.VacancyId)).Select(m => new Rejection(EmployerName.Key(m.Company),
            new EmployerRejectionDto(m.VacancyId, m.Title, m.VacancyId is { } id ? $"https://hh.ru/vacancy/{Uri.EscapeDataString(id)}" : null, null,
                m.Discard ? RejectionKind.Discard : RejectionKind.Chat, m.At))));
        return found.Where(r => r.Employer != "").ToList();
    }
}
