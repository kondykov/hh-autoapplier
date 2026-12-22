using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Queries.Dialogs;

public class GetDialogQueryHandler(
    IAppDbContext db,
    ICurrentUser current
) : IQueryHandler<GetDialogQuery, GetDialogResult>
{
    public async Task<GetDialogResult> Handle(GetDialogQuery query, CancellationToken ct = default)
    {
        var message = await db.EmployerMessages.AsNoTracking().Where(m => m.UserId == current.Id && m.ChatId == query.ChatId)
            .Select(EmployerMessageDto.Projection).FirstOrDefaultAsync(ct);
        return message is null ? new NotFoundError($"Чат {query.ChatId} не найден") : message;
    }
}
