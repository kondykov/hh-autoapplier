using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Domain.Searches;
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
    DeepPasses deepPasses,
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

        // Капча на одном сайте не останавливает остальные (#32); остановились все — дальше идти нечем
        foreach (var source in pass.Sources)
            await UnlessBlockedAsync(pass, async () =>
            {
                foreach (var search in searches.Where(s => s.Sources.Contains(source.Key)))
                    await CollectSearchAsync(pass, source, search, searches.Count, ct);
                return true;
            });
        if (AllStopped(pass))
            return Stopped(pass);

        foreach (var waiting in await InScopeAsync((ConfirmWaitingStep step) => step.FindAsync(pass, ct)))
        {
            if (!await UnlessBlockedAsync(pass, () => InScopeAsync((ConfirmWaitingStep step) => step.RunAsync(pass, waiting, ct))))
                break;
            if (AllStopped(pass))
                return Stopped(pass);
        }

        await InScopeAsync(async (SkipRepostsStep step) =>
        {
            await step.RunAsync(pass, ct);
            return true;
        });

        await InScopeAsync(async (SkipOtherSiteTwinsStep step) =>
        {
            await step.RunAsync(pass, ct);
            return true;
        });

        await InScopeAsync(async (SkipCrowdedStep step) =>
        {
            await step.RunAsync(pass, ct);
            return true;
        });

        foreach (var id in await InScopeAsync((CheckArchiveStep step) => step.FindAsync(pass, ct)))
        {
            if (!await UnlessBlockedAsync(pass, () => InScopeAsync((CheckArchiveStep step) => step.RunAsync(pass, id, ct))))
                break;
            if (AllStopped(pass))
                return Stopped(pass);
        }

        // Остальные сайты собраны, но об остановке надо сказать: её видно в состоянии сбора и в уведомлении
        if (pass.Stopped.Count > 0)
            return Stopped(pass);

        logger.LogInformation("Сбор: источников {Src}, поисков {S}, просмотрено {Seen}, новых {Added} (в очередь {Q}, отсеяно {Sk})",
            pass.Sources.Count, searches.Count, pass.Seen, pass.Added, pass.Queued, pass.Skipped);
        return new CollectResultDto(searches.Count, pass.Seen, pass.Added, pass.Queued, pass.Skipped);
    }

    // Блокировка источника — отметка в проходе, а не конец прохода; true — продолжать с оставшимися
    private async Task<bool> UnlessBlockedAsync(CollectionPass pass, Func<Task<bool>> run)
    {
        try
        {
            return await run();
        }
        catch (SourceBlockedException e)
        {
            logger.LogWarning("{Message}. Новых до остановки: {Added}", e.Message, pass.Added);
            pass.Stop(e);
            return true;
        }
    }

    private static bool AllStopped(CollectionPass pass) => pass.Sources.Count > 0 && pass.Working.Count == 0;

    private static SourceUnavailableError Stopped(CollectionPass pass) => new(string.Join(". ", pass.Stopped));

    // Один поиск: обычная выдача, а если она длиннее, чем источник отдаёт по запросу, — раз в сутки по частям (#161).
    // Первая страница запроса целиком (самые новые) к этому моменту уже собрана, остальные её страницы повторяются в частях
    private async Task CollectSearchAsync(CollectionPass pass, IVacancySource source, SearchProfile search, int searches, CancellationToken ct)
    {
        IReadOnlyList<SearchPart> parts = [];
        int? found = null;
        await TurnPagesAsync(null, total =>
        {
            found = total;
            if (total <= source.ResultLimit || total is null || !_opt.SplitLongResults || _opt.MaxPages < CollectorOptions.FullPages)
                return true;

            parts = source.Parts(search);
            if (parts.Count > 0 && deepPasses.TryStart(source.Name, search.Id))
                return false;

            parts = [];
            return true;
        });
        if (parts.Count == 0)
            return;

        logger.LogInformation("Сбор: «{Search}» — нашлось {Total}, больше предела {Limit}; листаем по частям: {Parts}",
            search.Name, found, source.ResultLimit, parts.Count);
        foreach (var part in parts)
        {
            await pages.PauseAsync(ct);
            await TurnPagesAsync(part, total =>
            {
                if (total > source.ResultLimit)
                    logger.LogWarning("Сбор: «{Search}», {Part} — нашлось {Total}, больше предела {Limit}: часть вакансий не видна, сузьте поиск",
                        search.Name, part.Name, total, source.ResultLimit);
                return true;
            });
        }

        // onFirst — после первой страницы, получает размер выдачи; false — дальше не листать
        async Task TurnPagesAsync(SearchPart? part, Func<int?, bool> onFirst)
        {
            var name = part is null ? search.Name : $"{search.Name}, {part.Name}";
            for (var page = 0; page < _opt.MaxPages; page++)
            {
                if (page > 0)
                    await pages.PauseAsync(ct);

                // Новый блок (#161): прошлый дошёл до конца, значит выдача длиннее — пауза побольше, как у человека
                if (IsBlockStart(page, _opt.PageBlock))
                {
                    logger.LogInformation("Сбор: «{Search}» — выдача не кончилась на {Pages} стр., следующий блок после паузы", name, page);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0, _opt.BlockPauseSeconds)), ct);
                }

                progress.At(name, page + 1, searches);
                var (more, total) = await InScopeAsync((CollectPageStep step) => step.RunAsync(pass, source, search, page, part, ct));
                if (page == 0 && !onFirst(total) || !more)
                    break;
            }
        }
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
