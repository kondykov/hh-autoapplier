using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Commands.Collecting;

// Проход сбора: порядок шагов и паузы между ними. Проход идёт десятки минут, поэтому каждый шаг — в своём scope
// с коротким контекстом EF (#176): страница выдачи, одна ждущая вакансия, уборка повторов, одна проверка архива
public class CollectVacanciesCommandHandler(
    IAppDbContext db,
    IEnumerable<IVacancySource> sources,
    IServiceScopeFactory scopes,
    IOptions<CollectorOptions> options,
    IUserService users,
    CollectionProgress progress,
    SourcePages pages,
    ILogger<CollectVacanciesCommandHandler> logger
) : ICommandHandler<CollectVacanciesCommand, CollectVacanciesResult>
{
    public const string FailedMessage = "сбор завершился ошибкой, подробности в журнале сервера";

    // Сколько вакансия должна не встречаться, чтобы её проверить, и как часто проверять снова (#70); тот же срок у переоценки (#147)
    public static readonly TimeSpan ArchiveCheckAfter = TimeSpan.FromHours(24);

    private readonly CollectorOptions _opt = options.Value;

    public async Task<CollectVacanciesResult> Handle(CollectVacanciesCommand command, CancellationToken ct = default)
    {
        if (!command.Reserved && !progress.TryBegin(command.Trigger))
            return new ConflictError("Сбор уже идёт");

        try
        {
            var result = await CollectAsync(ct);
            if (result.Value is CollectResultDto done)
                progress.Finish(done);
            else if (result.Value is Error error)
                progress.Fail(error.Message);

            return result;
        }
        catch (OperationCanceledException)
        {
            progress.Fail("сбор прерван");
            throw;
        }
        catch (Exception)
        {
            progress.Fail(FailedMessage);
            throw;
        }
    }

    private async Task<CollectVacanciesResult> CollectAsync(CancellationToken ct)
    {
        // Поиски всех пользователей; отклик получает владелец поиска — с его правилами и резюме
        // Заблокированных пропускаем: ни запросов к источнику, ни LLM за их счёт
        var blocked = await users.GetBlockedIdsAsync(ct);
        var searches = (await db.Searches.AsNoTracking().Where(s => s.Enabled).ToListAsync(ct))
            .Where(s => s.UserId is not { } owner || !blocked.Contains(owner)).ToList();
        var pass = new CollectionPass(sources.ToList(), blocked, _opt.MaxConfirmations);

        try
        {
            foreach (var source in pass.Sources)
                foreach (var search in searches)
                {
                    for (var page = 0; page < _opt.MaxPages; page++)
                    {
                        if (page > 0)
                            await pages.PauseAsync(ct);

                        // Новый блок (#161): прошлый дошёл до конца, значит выдача длиннее — пауза побольше, как у человека
                        if (IsBlockStart(page, _opt.PageBlock))
                        {
                            logger.LogInformation("Сбор: «{Search}» — выдача не кончилась на {Pages} стр., следующий блок после паузы", search.Name, page);
                            await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, _opt.BlockPauseSeconds)), ct);
                        }

                        progress.At(search.Name, page + 1, searches.Count);
                        if (!await InScopeAsync((CollectPageStep step) => step.RunAsync(pass, source, search, page, ct)))
                            break;
                    }
                }

            foreach (var waiting in await InScopeAsync((ConfirmWaitingStep step) => step.FindAsync(pass, ct)))
                if (!await InScopeAsync((ConfirmWaitingStep step) => step.RunAsync(pass, waiting, ct)))
                    break;

            await InScopeAsync(async (SkipRepostsStep step) =>
            {
                await step.RunAsync(pass, ct);
                return true;
            });

            foreach (var id in await InScopeAsync((CheckArchiveStep step) => step.FindAsync(pass, ct)))
                if (!await InScopeAsync((CheckArchiveStep step) => step.RunAsync(pass, id, ct)))
                    break;
        }
        catch (SourceBlockedException e)
        {
            logger.LogWarning("{Message}. Новых до остановки: {Added}", e.Message, pass.Added);
            return new SourceUnavailableError(e.Message);
        }

        logger.LogInformation("Сбор: источников {Src}, поисков {S}, просмотрено {Seen}, новых {Added} (в очередь {Q}, отсеяно {Sk})",
            pass.Sources.Count, searches.Count, pass.Seen, pass.Added, pass.Queued, pass.Skipped);
        return new CollectResultDto(searches.Count, pass.Seen, pass.Added, pass.Queued, pass.Skipped);
    }

    // Шаг в своём scope: контекст EF живёт столько, сколько шаг
    private async Task<TResult> InScopeAsync<TStep, TResult>(Func<TStep, Task<TResult>> run) where TStep : notnull
    {
        await using var scope = scopes.CreateAsyncScope();
        return await run(scope.ServiceProvider.GetRequiredService<TStep>());
    }

    // Первая страница нового блока: не нулевая и кратная шагу (шаг 0 — блоков нет)
    public static bool IsBlockStart(int page, int block) => block > 0 && page > 0 && page % block == 0;
}
