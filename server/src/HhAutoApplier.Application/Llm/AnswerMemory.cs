using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Candidates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Llm;

// Сохранённые ответы анкет (#205): запомнить одобренное человеком и найти ответы на такие же вопросы
public class AnswerMemory(IAppDbContext db, TimeProvider clock, ILogger<AnswerMemory> logger)
{
    // Вызывать после сохранения отклика: сбой памяти не отменяет решение человека
    public async Task RememberAsync(JobApplication application, CancellationToken ct)
    {
        var approved = SavedAnswer.Reusable(application).Where(x => x.Question.Answer.Count > 0)
            .ToDictionary(x => SavedAnswer.KeyOf(x.Question), x => x.Question);
        if (approved.Count == 0 || application.UserId is not { } owner)
            return;

        var saved = await Find(application.UserId, approved.Keys).ToDictionaryAsync(s => s.Key, ct);
        var now = clock.GetUtcNow();
        foreach (var (key, question) in approved)
        {
            if (saved.TryGetValue(key, out var known))
                known.Confirm(question, now);
            else
                db.SavedAnswers.Add(SavedAnswer.Create(owner, question, now));
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e)
        {
            // Тот же вопрос одновременно одобрили в другой вакансии или удалили из списка: ответ запомнится в следующий раз
            logger.LogWarning(e, "Ответы анкеты {Vacancy} не запомнены", application.VacancyId);
            foreach (var entry in db.ChangeTracker.Entries<SavedAnswer>().ToList())
                entry.State = EntityState.Detached;
        }
    }

    // Номер вопроса (с 0) → сохранённый ответ владельца отклика; устаревшие не подходят
    public async Task<IReadOnlyDictionary<int, IReadOnlyCollection<string>>> RecallAsync(JobApplication application, CancellationToken ct)
    {
        var questions = SavedAnswer.Reusable(application).ToDictionary(x => SavedAnswer.KeyOf(x.Question), x => x.Index);
        var saved = await Find(application.UserId, questions.Keys).AsNoTracking().ToListAsync(ct);
        var now = clock.GetUtcNow();
        return saved.Where(s => !s.IsStale(now)).ToDictionary(s => questions[s.Key], IReadOnlyCollection<string> (s) => s.Answer);
    }

    private IQueryable<SavedAnswer> Find(Guid? userId, IEnumerable<string> keys)
    {
        var list = keys.ToList();
        return db.SavedAnswers.Where(s => s.UserId == userId && list.Contains(s.Key));
    }
}
