using HhAutoApplier.Application.Commands.Candidates;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Queries.Candidates;
using Microsoft.AspNetCore.Mvc;

namespace HhAutoApplier.Api.Controllers;

[Tags("Сохранённые ответы анкет")]
[Route("api/profile/answers")]
public class SavedAnswersController : ApiController
{
    /// <summary>
    /// Ответы анкет, одобренные на проверке (#205): подставляются в такие же вопросы других вакансий без LLM.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<SavedAnswerDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ForbiddenError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetAll(Guid? userId, [FromServices] GetSavedAnswersQueryHandler handler, CancellationToken ct)
    {
        return FromResult((await handler.Handle(new GetSavedAnswersQuery(userId), ct)).Value);
    }

    /// <summary>
    /// Поправить или заново подтвердить ответ. Варианты — только из вопроса.
    /// </summary>
    [HttpPut("{id:int}")]
    [ProducesResponseType(typeof(SavedAnswerDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Change(
        int id,
        [FromBody] ChangeSavedAnswerCommand command,
        [FromServices] ChangeSavedAnswerCommandHandler handler,
        CancellationToken ct
    )
    {
        return FromResult((await handler.Handle(command with { Id = id }, ct)).Value);
    }

    /// <summary>
    /// Забыть ответ.
    /// </summary>
    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id, [FromServices] DeleteSavedAnswerCommandHandler handler, CancellationToken ct)
    {
        return FromResult((await handler.Handle(new DeleteSavedAnswerCommand(id), ct)).Value);
    }
}
