using HhAutoApplier.Application.Abstractions;
using HhAutoApplier.Application.Cqrs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Domain;
using Microsoft.EntityFrameworkCore;

namespace HhAutoApplier.Application.Commands.Candidates;

public class ChangeSavedAnswerCommandHandler(
    IAppDbContext db,
    TimeProvider clock,
    ICurrentUser current
) : ICommandHandler<ChangeSavedAnswerCommand, ChangeSavedAnswerResult>
{
    public async Task<ChangeSavedAnswerResult> Handle(ChangeSavedAnswerCommand command, CancellationToken ct = default)
    {
        var saved = await db.SavedAnswers.FirstOrDefaultAsync(s => s.Id == command.Id && s.UserId == current.Id, ct);
        if (saved is null)
            return new NotFoundError($"Сохранённый ответ {command.Id} не найден");

        try
        {
            saved.Change(command.Answer, clock.GetUtcNow());
        }
        catch (DomainException e)
        {
            return new ValidationError(e.Message);
        }

        await db.SaveChangesAsync(ct);
        return SavedAnswerDto.From(saved, clock.GetUtcNow());
    }
}
