using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Commands.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Collecting;

// Шаг сбора: ждущие отклики с уже отправленным двойником (#158) — до проверки архива: она дорогая, а эти отклики не нужны.
// Конфликт с параллельным изменением — не ошибка сбора: повторится в следующем проходе
public class SkipRepostsStep(IAppDbContext db, TimeProvider clock, ILogger<SkipRepostsStep> logger)
{
    public async Task RunAsync(CollectionPass pass, CancellationToken ct)
    {
        var count = await RepostedVacancies.SweepAsync(db, pass.Blocked, clock.GetUtcNow(), ct);
        if (count == 0)
            return;

        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Сбор: повторных публикаций убрано из очереди: {Count}", count);
        }
        catch (DbUpdateException e)
        {
            logger.LogWarning(e, "Сбор: повторные публикации не убраны");
        }
    }
}
