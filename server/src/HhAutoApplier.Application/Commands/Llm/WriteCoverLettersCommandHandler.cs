using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Domain.Applications;
using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Domain.Vacancies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HhAutoApplier.Application.Commands.Llm;

public class WriteCoverLettersCommandHandler(
    IAppDbContext db,
    ILlmClient llm,
    TimeProvider clock,
    IUserService users,
    LlmPipelineGate gate,
    LlmUserQuota quota,
    IOptions<LlmOptions> options,
    ILogger<WriteCoverLettersCommandHandler> logger
) : ICommandHandler<WriteCoverLettersCommand, WriteCoverLettersResult>
{
    // Попыток на письмо за проход: первая и одна исправленная, если письмо не прошло проверку
    private const int MaxAttempts = 2;

    // Сверх них — повторы письма, которое верно по фактам, но звучит как шаблон: недорогие модели обходят запреты промпта
    private const int MaxStyleAttempts = 2;

    public async Task<WriteCoverLettersResult> Handle(WriteCoverLettersCommand command, CancellationToken ct = default)
    {
        if (!llm.IsConfigured)
            return new LlmUnavailableError("LLM не настроена: задайте LLM_API_KEY");

        using var pass = await gate.EnterAsync(ct);

        // Письма, которые дважды не прошли сверку с фактами (цифры, заглушки, обещания, технологии, утверждения) или не разобраны (#80), сутки не переписываются:
        // конвейер идёт раз в минуту, без паузы это цикл запросов к LLM. Сбой провайдера не считается: ответа не было, письма
        // должны написаться после восстановления. Без письма расширение возьмёт свой шаблон. Считается по отклику — вакансия
        // и её владелец (#57): неудачи с профилем одного пользователя не лишают писем другого
        var since = clock.GetUtcNow().AddDays(-1);
        var usage = await quota.LoadAsync(ct);
        var exhausted = usage.Exhausted;
        var candidates = db.ActiveApplications(await users.GetBlockedIdsAsync(ct))
            .Where(a => (a.Status == VacancyStatus.Queued || a.Status == VacancyStatus.Review) && a.CoverLetter == null && !exhausted.Contains(a.UserId));
        if (command.VacancyId is { } single)
            candidates = candidates.Where(a => a.VacancyId == single && a.UserId == command.UserId);
        var queued = await candidates
            .Where(a => command.VacancyId != null || db.LlmCalls.Count(c => c.Purpose == CoverLetterWriting.Purpose && c.Error != null
                                               && (c.Error == LlmCall.Unparsed || c.Error.StartsWith(CoverLetterWriting.FiguresError) || c.Error.StartsWith(CoverLetterWriting.PlaceholdersError)
                                                   || c.Error.StartsWith(CoverLetterWriting.PromisesError) || c.Error.StartsWith(CoverLetterWriting.TechnologiesError)
                                                   || c.Error.StartsWith(CoverLetterWriting.ClaimsError))
                                               && c.CreatedAt > since && c.VacancyId == a.VacancyId && c.UserId == a.UserId) < MaxAttempts)
            .OrderByDescending(a => a.Score).ThenByDescending(a => a.Vacancy.PublishedAt).Take(command.Limit).ToListAsync(ct);
        if (queued.Count == 0)
            return new CoverLettersResultDto(0, 0, 0, null);

        // Резюме ищется у владельца отклика: имена у разных пользователей совпадают
        var resumes = await db.ResumesOf(queued).ToDictionaryAsync(r => (r.UserId, r.Name), ct);
        // Профиль кандидата (#35) — владельца отклика
        var profiles = await db.ProfilesOf(queued).ToListAsync(ct);
        // Модели владельцев откликов (#107)
        var choices = await LlmChoices.LoadAsync(db, queued.Select(a => a.UserId), ct);

        int written = 0, failed = 0;
        string? stoppedBy = null;
        foreach (var application in queued)
        {
            // Доля кончилась за этот проход: письмо будет в следующие сутки, расширение возьмёт шаблон, если откликнется раньше
            if (usage.IsExhausted(application.UserId))
                continue;

            var resume = application.ResumeProfile is { } name ? resumes.GetValueOrDefault((application.UserId, name)) : null;
            var profile = profiles.FirstOrDefault(p => p.UserId == application.UserId);
            var first = CoverLetterWriting.BuildRequest(application.Vacancy, resume, profile, application.LetterRequests);
            var facts = CoverLetterWriting.Facts(application.Vacancy, resume, profile);
            var request = first;
            var done = false;
            string? rejected = null;
            var styled = 0;
            (string Letter, string Model, int Problems)? spare = null;
            for (var attempt = 1; attempt <= MaxAttempts && !done; attempt++)
            {
                if (!usage.TryTake(application.UserId))
                    break;

                var ask = new LlmAttempt(CoverLetterWriting.Purpose, application.VacancyId, application.UserId, request);
                LlmResult result;
                try
                {
                    result = await ask.SendAsync(llm, choices, ct);
                }
                catch (LlmUnavailableException e)
                {
                    // Лимит или провайдер недоступен: остальные остаются без письма до следующего запуска
                    if (ask.Failure(e, clock.GetUtcNow()) is { } failure)
                        db.LlmCalls.Add(failure);
                    await db.SaveChangesAsync(ct);
                    stoppedBy = e.Message;
                    break;
                }

                // Не письмо — вакансия остаётся без письма: расширение возьмёт свой шаблон, если откликнется раньше
                if (CoverLetterWriting.Parse(result.Content) is not { } letter)
                {
                    db.LlmCalls.Add(ask.Answer(result, LlmCall.Unparsed, clock.GetUtcNow()));
                    // С открытыми просьбами шаблон расширения не подходит: письмо пишет человек, иначе отклик завис бы вне очереди
                    if (application.AwaitsClosingLetter)
                        rejected = LlmCall.Unparsed;
                    break;
                }

                letter = LetterStyle.WithFrame(CoverLetterWriting.WithoutCauses(LetterStyle.Polish(letter), facts), resume?.LetterTemplate);

                // Письмо сверяется только с фактами о кандидате: ни текст вакансии, ни неверное письмо в повторном запросе фактами не считаются
                var figures = CoverLetterWriting.UnsupportedFigures(letter, facts, application.Vacancy);
                var placeholders = CoverLetterWriting.Placeholders(letter, facts);
                var promises = CoverLetterClaims.Promises(letter, facts);
                var technologies = CoverLetterClaims.Technologies(letter, facts, application.Vacancy);
                if (technologies.Count > 0 && figures.Count + placeholders.Count + promises.Count == 0 && CoverLetterClaims.Cut(letter, technologies) is { } clean)
                    (letter, technologies) = (clean, []);
                if (figures.Count > 0 || placeholders.Count > 0 || promises.Count > 0 || technologies.Count > 0)
                {
                    rejected = CoverLetterWriting.Problem(figures, placeholders, promises, technologies);
                    db.LlmCalls.Add(ask.Answer(result, rejected, clock.GetUtcNow()));
                    request = CoverLetterWriting.Retry(first, letter, figures, placeholders, promises, technologies);
                    continue;
                }

                var style = CoverLetterWriting.StyleProblems(letter, facts);
                if (styled == 0)
                    style = [.. style, .. CoverLetterWriting.Thin(letter, facts)];
                if (style.Count > 0 && styled < MaxStyleAttempts)
                {
                    db.LlmCalls.Add(ask.Answer(result, $"{LetterStyle.Error}: {string.Join("; ", style)}", clock.GetUtcNow()));
                    request = CoverLetterWriting.Retry(first, letter, [], style: style);
                    if (spare is null || style.Count <= spare.Value.Problems)
                        spare = (letter, result.Model, style.Count);
                    styled++;
                    attempt--;
                    continue;
                }

                // Остальные утверждения о кандидате словарём не поймать: их сверяет второй запрос (#134)
                var check = options.Value.CheckLetters
                    ? await CheckAsync(application, letter, facts, usage, choices, ct)
                    : new LetterCheck([], null, null);
                if (check.Claims is { Count: > 0 } wrong && CoverLetterCheck.Cut(letter, wrong) is { } cut)
                {
                    letter = cut;
                    style = CoverLetterWriting.StyleProblems(letter, facts);
                }
                else if (check.Claims is not { Count: 0 } && check.Unchecked is null)
                {
                    rejected = check.Claims is { } claims
                        ? CoverLetterWriting.Problem([], [], claims: claims)
                        : $"{CoverLetterWriting.ClaimsError}: проверка не разобрана";
                    db.LlmCalls.Add(ask.Answer(result, rejected, clock.GetUtcNow()));
                    // Неразобранная проверка — не замечание к письму: письмо пишется заново без подсказок
                    request = check.Claims is null ? first : CoverLetterWriting.Retry(first, letter, [], claims: check.Claims);
                    continue;
                }

                db.LlmCalls.Add(ask.Answer(result, null, clock.GetUtcNow()));
                application.SetCoverLetter(letter, result.Model, clock.GetUtcNow());
                // Просьбы к письму (#72): проверки выше видели письмо модели, значения дописывает сервер
                application.CloseLetterRequests(profile, resume?.LetterTemplate, clock.GetUtcNow());
                // Проверить не удалось: письмо не теряется, но само не уходит. Отклику уже на проверке пометка дописывается к его причине
                if (check.Unchecked is { } why)
                    Note(application, $"утверждения не сверены с резюме: {why}");
                if (style.Count > 0)
                    NoteStyle(application, style, "");
                stoppedBy = check.StoppedBy;
                done = true;
            }

            // Переписывая ради стиля, модель выдумала факты или провайдер перестал отвечать: остаётся прежний текст, его правит человек.
            // Утверждения сверяются и в нём, если есть кому
            if (!done && spare is { } kept)
            {
                var check = !options.Value.CheckLetters ? new LetterCheck([], null, null)
                    : stoppedBy is not null ? new LetterCheck([], stoppedBy, stoppedBy)
                    : await CheckAsync(application, kept.Letter, facts, usage, choices, ct);
                stoppedBy ??= check.StoppedBy;
                var unverified = check.Unchecked is not null || check.Claims is null;
                if ((check.Claims is { Count: > 0 } wrong ? CoverLetterCheck.Cut(kept.Letter, wrong) : kept.Letter) is { } letter)
                {
                    application.SetCoverLetter(letter, kept.Model, clock.GetUtcNow());
                    application.CloseLetterRequests(profile, resume?.LetterTemplate, clock.GetUtcNow());
                    if (CoverLetterWriting.StyleProblems(letter, facts) is { Count: > 0 } style)
                        NoteStyle(application, style, unverified ? "; утверждения не сверены с резюме" : "");
                    else if (unverified)
                        Note(application, "утверждения не сверены с резюме");
                    done = true;
                }
                else
                {
                    rejected = CoverLetterWriting.Problem([], [], claims: check.Claims);
                }
            }

            // Письмо не прошло проверку и после повтора: решает человек, черновик — в журнале LlmCalls. Письмо с заглушками
            // не записывается: «Одобрить» в Telegram отправило бы его как есть, без письма расширение возьмёт свой шаблон
            if (!done && rejected is not null && stoppedBy is null)
                application.RequireLetterReview(rejected, clock.GetUtcNow());

            // Пока LLM писала, отклик одобрили со своим письмом или отправили — письмо LLM не записывается поверх
            if (!await db.SaveOrDiscardAsync(application, ct))
            {
                logger.LogInformation("Письмо LLM {Vacancy}: отклик изменился, пока LLM писала, — письмо отброшено", application.VacancyId);
                done = false;
            }
            if (stoppedBy is not null)
                break;
            if (done)
                written++;
            else
                failed++;
        }

        var remaining = await db.JobApplications.CountAsync(a => (a.Status == VacancyStatus.Queued || a.Status == VacancyStatus.Review) && a.CoverLetter == null, ct);
        logger.LogInformation("Письма LLM: написано {Written}, не разобрано {Failed}, без письма в очереди {Remaining}",
            written, failed, remaining);
        return new CoverLettersResultDto(written, failed, remaining, stoppedBy);
    }

    // Повторы не помогли: письмо верно по фактам, но звучит как шаблон — на проверку с пометкой
    private void NoteStyle(JobApplication application, IReadOnlyList<string> style, string suffix) =>
        Note(application, $"{LetterStyle.Error}: {string.Join("; ", style)}{suffix}");

    private void Note(JobApplication application, string note)
    {
        if (application.Status == VacancyStatus.Queued)
            application.RequireLetterReview(note, clock.GetUtcNow());
        else
            application.NoteLetter(note);
    }

    // Claims — неподтверждённые отрывки, null — ответ не разобран; Unchecked — почему проверки не было; StoppedBy — провайдер не ответил
    private sealed record LetterCheck(IReadOnlyList<string>? Claims, string? Unchecked, string? StoppedBy);

    private async Task<LetterCheck> CheckAsync(JobApplication application, string letter, string facts, LlmQuotaUsage usage, LlmChoices choices, CancellationToken ct)
    {
        if (!usage.TryTake(application.UserId))
            return new LetterCheck([], "исчерпана доля запросов к LLM", null);

        var ask = new LlmAttempt(CoverLetterCheck.Purpose, application.VacancyId, application.UserId, CoverLetterCheck.BuildRequest(letter, facts, application.Vacancy.Title, application.Vacancy.Company));
        LlmResult result;
        try
        {
            result = await ask.SendAsync(llm, choices, ct);
        }
        catch (LlmUnavailableException e)
        {
            if (ask.Failure(e, clock.GetUtcNow()) is { } failure)
                db.LlmCalls.Add(failure);
            return new LetterCheck([], e.Message, e.Message);
        }

        var claims = CoverLetterCheck.Parse(result.Content, letter, facts, application.Vacancy.Title, application.Vacancy.Company);
        db.LlmCalls.Add(ask.Answer(result, claims is null ? LlmCall.Unparsed : null, clock.GetUtcNow()));
        return new LetterCheck(claims, null, null);
    }
}
