using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Domain.Dialogs;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Dialogs;

// Свои подтверждённые ответы, которые ждут расширения (#48), старые первыми
public record GetPendingRepliesQuery;

public class GetPendingRepliesQueryHandler(IAppDbContext db, ICurrentUser current) : IQueryHandler<GetPendingRepliesQuery, List<PendingReplyDto>>
{
    private const int MaxReplies = 20;

    public Task<List<PendingReplyDto>> Handle(GetPendingRepliesQuery query, CancellationToken ct = default) =>
        db.EmployerMessages.AsNoTracking().Where(m => m.UserId == current.Id && m.ReplyState == ReplyState.Approved)
            .OrderBy(m => m.ReplyAt).Take(MaxReplies)
            .Select(m => new PendingReplyDto(m.ChatId, m.MessageId, m.Title, m.Company)).ToListAsync(ct);
}
