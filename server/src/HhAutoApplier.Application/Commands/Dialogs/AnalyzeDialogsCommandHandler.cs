using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Llm;
using HhAutoApplier.Application.Notifications;
using HhAutoApplier.Domain.Dialogs;
using HhAutoApplier.Domain.Llm;
using HhAutoApplier.Domain.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HhAutoApplier.Application.Commands.Dialogs;

public class AnalyzeDialogsCommandHandler(
    IAppDbContext db,
    ILlmClient llm,
    TimeProvider clock,
    IUserService users,
    Notifier notifier,
    LlmPipelineGate gate,
    LlmUserQuota quota,
    ILogger<AnalyzeDialogsCommandHandler> logger
) : ICommandHandler<AnalyzeDialogsCommand, AnalyzeDialogsResult>
{
    public async Task<AnalyzeDialogsResult> Handle(AnalyzeDialogsCommand command, CancellationToken ct = default)
    {
        if (!llm.IsConfigured)
            return new LlmUnavailableError("LLM не настроена: задайте LLM_API_KEY");

        using var pass = await gate.EnterAsync(ct);
        var blocked = await users.GetBlockedIdsAsync(ct);
        var usage = await quota.LoadAsync(ct);
        var exhausted = usage.Exhausted;
        var waiting = await db.EmployerMessages.Where(m => m.Kind == null && !blocked.Contains(m.UserId) && !exhausted.Contains(m.UserId))
            .OrderBy(m => m.ReceivedAt).Take(command.Limit).ToListAsync(ct);
        if (waiting.Count == 0)
            return new DialogsAnalysisResultDto(0, 0, 0, null);

        // Резюме — то, с которым откликались на вакансию чата
        var userIds = waiting.Select(m => m.UserId).Distinct().ToList();
        var vacancyIds = waiting.Select(m => m.VacancyId).OfType<string>().Distinct().ToList();
        var applied = await db.JobApplications.AsNoTracking()
            .Where(a => a.UserId != null && userIds.Contains(a.UserId.Value) && vacancyIds.Contains(a.VacancyId) && a.ResumeProfile != null)
            .Select(a => new { UserId = a.UserId!.Value, a.VacancyId, a.ResumeProfile })
            .ToDictionaryAsync(a => (a.UserId, a.VacancyId), a => a.ResumeProfile!, ct);
        var resumes = await db.Resumes.AsNoTracking().Where(r => r.UserId != null && userIds.Contains(r.UserId.Value))
            .ToDictionaryAsync(r => (r.UserId!.Value, r.Name), ct);
        var profiles = await db.CandidateProfiles.AsNoTracking().Where(p => p.UserId != null && userIds.Contains(p.UserId.Value)).ToListAsync(ct);
        // Модели владельцев сообщений (#107)
        var choices = await LlmChoices.LoadAsync(db, userIds.Select(id => (Guid?)id), ct);

        int analyzed = 0, failed = 0;
        string? stoppedBy = null;
        foreach (var message in waiting)
        {
            // Доля кончилась за этот проход: сообщение ждёт следующих суток
            if (!usage.TryTake(message.UserId))
                continue;

            var resume = message.VacancyId is { } v && applied.GetValueOrDefault((message.UserId, v)) is { } name
                ? resumes.GetValueOrDefault((message.UserId, name))
                : null;
            var request = DialogAnalysis.BuildRequest(message, resume, profiles.FirstOrDefault(p => p.UserId == message.UserId),
                await HistoryAsync(message, ct));
            var prompt = VacancyAssessment.Serialize(request);
            var subject = message.VacancyId ?? $"chat:{message.ChatId}";

            LlmResult result;
            try
            {
                result = await llm.CompleteAsync(request with { Purpose = DialogAnalysis.Purpose, Provider = choices.For(message.UserId, DialogAnalysis.Purpose) }, ct);
            }
            catch (LlmUnavailableException e)
            {
                // Лимит или провайдер недоступен: остальные ждут следующего прохода
                if (!e.NotSent)
                    db.LlmCalls.Add(LlmCall.Failed(DialogAnalysis.Purpose, subject, "", prompt, e.Message, clock.GetUtcNow()).For(message.UserId));
                await db.SaveChangesAsync(ct);
                stoppedBy = e.Message;
                break;
            }

            var parsed = DialogAnalysis.Parse(result.Content);
            db.LlmCalls.Add((parsed is null
                ? LlmCall.Rejected(DialogAnalysis.Purpose, subject, result.Model, prompt, result.Content,
                    LlmCall.Unparsed, result.PromptTokens, result.CompletionTokens, clock.GetUtcNow())
                : LlmCall.Succeeded(DialogAnalysis.Purpose, subject, result.Model, prompt, result.Content,
                    result.PromptTokens, result.CompletionTokens, clock.GetUtcNow())).For(message.UserId).Via(result.Connection));

            // Не разобрано — «прочее» без черновика: иначе сообщение разбиралось бы каждый проход и тратило лимит
            if (parsed is { } analysis)
            {
                var now = clock.GetUtcNow();
                message.ApplyAnalysis(analysis.Kind, analysis.Summary, analysis.Reply, result.Model, now);
                foreach (var link in message.ExternalLinks.Where(link => link.MessageId == message.MessageId))
                {
                    var action = analysis.ExternalActions?.FirstOrDefault(action => action.Key == link.Key);
                    if (analysis.Kind == DialogKind.Rejection || analysis.ExternalActions is not null)
                        link.ApplyAnalysis(analysis.Kind != DialogKind.Rejection && action is not null, action?.Action, action?.DueAt, now);
                }
                analyzed++;
            }
            else
            {
                message.ApplyAnalysis(DialogKind.Other, "LLM не разобрала сообщение", null, result.Model, clock.GetUtcNow());
                failed++;
            }

            await db.SaveChangesAsync(ct);

            if (message.Kind is DialogKind.Invitation or DialogKind.Question)
                await notifier.NotifyAsync(message.UserId, NotificationKind.EmployerReply, $"dialog:{message.ChatId}:{message.MessageId}",
                    BotTexts.EmployerReply(message), message.VacancyId, ct);
        }

        var remaining = await db.EmployerMessages.CountAsync(m => m.Kind == null, ct);
        logger.LogInformation("Разбор ответов работодателей: разобрано {Analyzed}, не разобрано {Failed}, ждут {Remaining}",
            analyzed, failed, remaining);
        return new DialogsAnalysisResultDto(analyzed, failed, remaining, stoppedBy);
    }

    // Что было в чате до разбираемого сообщения (#187), от старых к новым
    private async Task<List<ChatMessage>> HistoryAsync(EmployerMessage message, CancellationToken ct)
    {
        var latest = await db.ChatMessages.AsNoTracking()
            .Where(m => m.UserId == message.UserId && m.ChatId == message.ChatId && m.MessageId != message.MessageId && m.At <= message.At)
            .OrderByDescending(m => m.At).ThenByDescending(m => m.MessageId).Take(DialogAnalysis.MaxHistory).ToListAsync(ct);
        latest.Reverse();
        return latest;
    }
}
