using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Domain;
using HhAutoApplier.Domain.Dialogs;
using Microsoft.EntityFrameworkCore;
using OneOf;

namespace HhAutoApplier.Application.Commands.Dialogs;

// Общее для четырёх сценариев: своё сообщение, то же, что видел пользователь, и одна запись при одновременных запросах (xmin)
internal static class ReplyChange
{
    public static async Task<OneOf<EmployerMessage, NotFoundError, ConflictError>> ApplyAsync(IAppDbContext db, ICurrentUser current,
        long chatId, long? messageId, Action<EmployerMessage> change, CancellationToken ct)
    {
        var message = await db.EmployerMessages.FirstOrDefaultAsync(m => m.UserId == current.Id && m.ChatId == chatId, ct);
        if (message is null)
            return new NotFoundError($"Чат {chatId} не найден");
        if (messageId is { } id && message.MessageId != id)
            return new ConflictError("В чате уже новое сообщение работодателя");

        try
        {
            change(message);
            await db.SaveChangesAsync(ct);
        }
        catch (DomainException e)
        {
            return new ConflictError(e.Message);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new ConflictError("Сообщение уже обновлено другим запросом");
        }

        return message;
    }
}

public class ApproveReplyCommandHandler(IAppDbContext db, IExtractor<EmployerMessage, EmployerMessageDto> extractor, ICurrentUser current, TimeProvider clock)
    : ICommandHandler<ApproveReplyCommand, ChangeReplyResult>
{
    public async Task<ChangeReplyResult> Handle(ApproveReplyCommand command, CancellationToken ct = default)
    {
        var change = await ReplyChange.ApplyAsync(db, current, command.ChatId, command.MessageId, message => message.ApproveReply(command.Text, clock.GetUtcNow()), ct);
        return change.Match<ChangeReplyResult>(message => extractor.Extract(message), notFound => notFound, conflict => conflict);
    }
}

public class CancelReplyCommandHandler(IAppDbContext db, IExtractor<EmployerMessage, EmployerMessageDto> extractor, ICurrentUser current, TimeProvider clock)
    : ICommandHandler<CancelReplyCommand, ChangeReplyResult>
{
    public async Task<ChangeReplyResult> Handle(CancelReplyCommand command, CancellationToken ct = default)
    {
        var change = await ReplyChange.ApplyAsync(db, current, command.ChatId, null, message => message.CancelReply(clock.GetUtcNow()), ct);
        return change.Match<ChangeReplyResult>(message => extractor.Extract(message), notFound => notFound, conflict => conflict);
    }
}

public class ClaimReplyCommandHandler(IAppDbContext db, ICurrentUser current, TimeProvider clock)
    : ICommandHandler<ClaimReplyCommand, ClaimReplyResult>
{
    public async Task<ClaimReplyResult> Handle(ClaimReplyCommand command, CancellationToken ct = default)
    {
        var change = await ReplyChange.ApplyAsync(db, current, command.ChatId, command.MessageId, message => message.ClaimReply(clock.GetUtcNow()), ct);
        return change.Match<ClaimReplyResult>(message => new ClaimedReplyDto(message.ChatId, message.MessageId, message.Reply!), notFound => notFound, conflict => conflict);
    }
}

public class ReportReplyCommandHandler(IAppDbContext db, IExtractor<EmployerMessage, EmployerMessageDto> extractor, ICurrentUser current, TimeProvider clock)
    : ICommandHandler<ReportReplyCommand, ChangeReplyResult>
{
    public async Task<ChangeReplyResult> Handle(ReportReplyCommand command, CancellationToken ct = default)
    {
        var change = await ReplyChange.ApplyAsync(db, current, command.ChatId, command.MessageId, message => message.ReportReply(command.Sent, command.Error, clock.GetUtcNow()), ct);
        return change.Match<ChangeReplyResult>(message => extractor.Extract(message), notFound => notFound, conflict => conflict);
    }
}
