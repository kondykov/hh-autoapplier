using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Errors;
using Microsoft.EntityFrameworkCore;
using OneOf.Types;

namespace HhAutoApplier.Application.Commands.Candidates;

public class DeleteSavedAnswerCommandHandler(IAppDbContext db, ICurrentUser current) : ICommandHandler<DeleteSavedAnswerCommand, DeleteSavedAnswerResult>
{
    public async Task<DeleteSavedAnswerResult> Handle(DeleteSavedAnswerCommand command, CancellationToken ct = default)
    {
        var deleted = await db.SavedAnswers.Where(s => s.Id == command.Id && s.UserId == current.Id).ExecuteDeleteAsync(ct);
        return deleted > 0 ? new Success() : new NotFoundError($"Сохранённый ответ {command.Id} не найден");
    }
}
