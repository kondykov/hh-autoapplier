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

// Отдельный проход после писем: сбой провайдера не теряет готовое письмо, ответы допишутся следующим проходом.
// Отклик всё это время на проверке, без одобрения человека он не уйдёт
public class AnswerLetterRequestsCommandHandler(
    IAppDbContext db,
    ILlmClient llm,
    TimeProvider clock,
    IUserService users,
    LlmPipelineGate gate,
    LlmUserQuota quota,
    IOptions<LlmOptions> options,
    ILogger<AnswerLetterRequestsCommandHandler> logger
) : ICommandHandler<AnswerLetterRequestsCommand, AnswerLetterRequestsResult>
{
    public async Task<AnswerLetterRequestsResult> Handle(AnswerLetterRequestsCommand command, CancellationToken ct = default)
    {
        if (!llm.IsConfigured)
            return new LlmUnavailableError("LLM не настроена: задайте LLM_API_KEY");

        using var pass = await gate.EnterAsync(ct);

        var usage = await quota.LoadAsync(ct);
        var exhausted = usage.Exhausted;
        // Письмо, поправленное человеком, не дополняется. На одно письмо — не больше MaxAttempts ответов модели, принятый ответ — последний:
        // чего нет в профиле, того не появится и через минуту. Новое письмо — новые попытки
        var waiting = await db.ActiveApplications(await users.GetBlockedIdsAsync(ct))
            .Where(a => (a.Status == VacancyStatus.Queued || a.Status == VacancyStatus.Review) && a.LetterRequestsState == LetterRequestsState.Found
                        && a.CoverLetter != null && a.CoverLetterModel != JobApplication.ManualLetter && !exhausted.Contains(a.UserId))
            .Where(a => db.LlmCalls.Count(c => c.Purpose == LetterAnswering.Purpose && c.Model != "" && c.CreatedAt >= a.CoverLetterAt
                                               && c.VacancyId == a.VacancyId && c.UserId == a.UserId) < LetterAnswering.MaxAttempts
                        && !db.LlmCalls.Any(c => c.Purpose == LetterAnswering.Purpose && c.Model != "" && c.Error == null && c.CreatedAt >= a.CoverLetterAt
                                                 && c.VacancyId == a.VacancyId && c.UserId == a.UserId))
            .OrderByDescending(a => a.Score).ThenByDescending(a => a.Vacancy.PublishedAt).ToListAsync(ct);
        var applications = waiting.Where(a =>
        {
            a.NormalizeLetterRequests();
            return LetterAnswering.Open(a).Count > 0 || a.HasReadyAnswers;
        }).Take(command.Limit).ToList();
        if (applications.Count == 0)
            return new LetterAnswersResultDto(0, 0, null);

        var resumes = await db.ResumesOf(applications).ToDictionaryAsync(r => (r.UserId, r.Name), ct);
        var profiles = await db.ProfilesOf(applications).ToListAsync(ct);
        var choices = await LlmChoices.LoadAsync(db, applications.Select(a => a.UserId), ct);

        int answered = 0, failed = 0;
        string? stoppedBy = null;
        foreach (var application in applications)
        {
            if (usage.IsExhausted(application.UserId))
                continue;

            var resume = application.ResumeProfile is { } name ? resumes.GetValueOrDefault((application.UserId, name)) : null;
            var facts = CoverLetterWriting.Facts(application.Vacancy, resume, profiles.FirstOrDefault(p => p.UserId == application.UserId));
            var since = application.CoverLetterAt;
            var used = await db.LlmCalls.CountAsync(c => c.Purpose == LetterAnswering.Purpose && c.Model != "" && c.CreatedAt >= since
                                                         && c.VacancyId == application.VacancyId && c.UserId == application.UserId, ct);
            var open = LetterAnswering.Open(application).ToDictionary();
            var accepted = new Dictionary<int, string>();
            string? note = null;
            IReadOnlyDictionary<int, IReadOnlyList<string>> problems = new Dictionary<int, IReadOnlyList<string>>();
            for (var attempt = used; attempt < LetterAnswering.MaxAttempts && open.Count > 0; attempt++)
            {
                if (!usage.TryTake(application.UserId))
                    break;

                var request = LetterAnswering.BuildRequest(application.Vacancy, facts, application.CoverLetter!, open);
                var ask = new LlmAttempt(LetterAnswering.Purpose, application.VacancyId, application.UserId,
                    problems.Count == 0 ? request : LetterAnswering.Retry(request, problems));
                LlmResult result;
                try
                {
                    result = await ask.SendAsync(llm, choices, ct);
                }
                catch (LlmUnavailableException e)
                {
                    if (ask.Failure(e, clock.GetUtcNow()) is { } failure)
                        db.LlmCalls.Add(failure);
                    stoppedBy = e.Message;
                    break;
                }

                if (LetterAnswering.Parse(result.Content, open.Keys)?.ToDictionary(a => a.Key,
                        a => a.Value is { } v ? v with { Task = !LetterAnswering.AboutCandidate(v, open[a.Key]) } : null) is not { } answers)
                {
                    db.LlmCalls.Add(ask.Answer(result, LlmCall.Unparsed, clock.GetUtcNow()));
                    continue;
                }

                // Модель ответила null — факта нет, просьба остаётся человеку. Пропущенная просьба спрашивается ещё раз
                foreach (var number in answers.Where(a => a.Value is null).Select(a => a.Key))
                    open.Remove(number);
                var bad = answers.Where(a => a.Value is not null)
                    .ToDictionary(a => a.Key, a => LetterAnswering.Problems(a.Value!, facts, application.Vacancy));
                // Стиль — повод переспросить, но не потерять верный ответ: на последней попытке он остаётся с пометкой
                var last = attempt + 1 >= LetterAnswering.MaxAttempts;
                var styled = false;
                foreach (var (number, found) in bad.Where(b => b.Value.Count == 0).ToList())
                    if (LetterStyle.Problems(answers[number]!.Text, LetterAnswering.MaxAnswer, technical: answers[number]!.Task) is { Count: > 0 } style)
                        (bad[number], styled) = last ? (found, true) : (style, styled);
                if (styled)
                    note = $"ответы: {LetterStyle.Error}";
                var good = answers.Where(a => a.Value is not null && bad[a.Key].Count == 0).ToDictionary(a => a.Key, a => a.Value!.Text);
                // Разбор задания о кандидате не говорит. Рассказ о нём без сверки в письмо не идёт: модель сочиняет случаи из практики
                var personal = good.Where(g => !answers[g.Key]!.Task).ToDictionary();
                if (personal.Count > 0 && options.Value.CheckLetters && stoppedBy is null)
                {
                    var (claims, why, stopped) = await CheckAsync(application, personal, facts, usage, choices, ct);
                    foreach (var (number, text) in claims)
                        bad[number] = [$"в профиле нет того, что сказано о кандидате: {text}"];
                    if (why is not null)
                        foreach (var number in personal.Keys)
                            bad[number] = [why];
                    stoppedBy = stopped;
                }
                else if (personal.Count > 0 && !options.Value.CheckLetters)
                {
                    note = NotChecked;
                }

                foreach (var (number, text) in good.Where(g => bad[g.Key].Count == 0))
                {
                    accepted[number] = text;
                    open.Remove(number);
                }

                problems = bad.Where(b => b.Value.Count > 0).ToDictionary(b => b.Key, b => b.Value);
                foreach (var number in open.Keys.Where(n => !problems.ContainsKey(n)))
                    problems = new Dictionary<int, IReadOnlyList<string>>(problems) { [number] = ["нет ответа на эту просьбу"] };
                db.LlmCalls.Add(ask.Answer(result, problems.Count == 0 ? null
                    : $"{LetterAnswering.Rejected}: {string.Join("; ", problems.Select(p => $"{p.Key} — {string.Join(", ", p.Value)}"))}", clock.GetUtcNow()));
                if (stoppedBy is not null)
                    break;
            }

            if (accepted.Count > 0 || application.HasReadyAnswers)
                application.AnswerLetterRequests(accepted, note, resume?.LetterTemplate, clock.GetUtcNow());

            // Пока LLM отвечала, отклик одобрили или поправили письмо — ответы не записываются поверх
            if (!await db.SaveOrDiscardAsync(application, ct))
            {
                logger.LogInformation("Ответы на просьбы {Vacancy}: отклик изменился, пока LLM отвечала, — ответы отброшены", application.VacancyId);
                accepted.Clear();
            }

            if (accepted.Count > 0)
                answered++;
            else
                failed++;
            if (stoppedBy is not null)
                break;
        }

        logger.LogInformation("Ответы на просьбы к письмам: вписаны {Answered}, без ответов {Failed}", answered, failed);
        return new LetterAnswersResultDto(answered, failed, stoppedBy);
    }

    private const string NotChecked = "ответы не сверены с профилем";

    // Выдуманное о кандидате ищет второй запрос, как у письма (#134). Unchecked — проверки не было
    private async Task<(IReadOnlyDictionary<int, string> Claims, string? Unchecked, string? StoppedBy)> CheckAsync(JobApplication application,
        IReadOnlyDictionary<int, string> answers, string facts, LlmQuotaUsage usage, LlmChoices choices, CancellationToken ct)
    {
        var none = new Dictionary<int, string>();
        if (!usage.TryTake(application.UserId))
            return (none, NotChecked, null);

        var text = string.Join("\n\n", answers.Values);
        var ask = new LlmAttempt(CoverLetterCheck.Purpose, application.VacancyId, application.UserId, CoverLetterCheck.BuildRequest(text, facts, application.Vacancy.Title, application.Vacancy.Company));
        try
        {
            var result = await ask.SendAsync(llm, choices, ct);
            var claims = CoverLetterCheck.Parse(result.Content, text, facts, application.Vacancy.Title, application.Vacancy.Company);
            db.LlmCalls.Add(ask.Answer(result, claims is null ? LlmCall.Unparsed : null, clock.GetUtcNow()));
            return claims is null
                ? (none, NotChecked, null)
                : (answers.Select(a => (a.Key, Found: CoverLetterCheck.In(a.Value, claims))).Where(a => a.Found.Count > 0)
                    .ToDictionary(a => a.Key, a => string.Join(", ", a.Found.Select(c => $"«{c}»"))), null, null);
        }
        catch (LlmUnavailableException e)
        {
            if (ask.Failure(e, clock.GetUtcNow()) is { } failure)
                db.LlmCalls.Add(failure);
            return (none, NotChecked, e.Message);
        }
    }
}
