using HhAutoApplier.Application.Commands.Organizations;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Queries.Organizations;
using Microsoft.AspNetCore.Mvc;

namespace HhAutoApplier.Api.Controllers;

// ?userId= здесь нет намеренно: по условиям Google досье показывается только тому, кто его запросил (#189)
[Tags("Организации")]
[Route("api/organizations")]
public class OrganizationsController : ApiController
{
    /// <summary>
    /// Компании своих вакансий и собранные досье; q — слова из названия. Здесь же — настроен ли поиск и расход дневного лимита.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(OrganizationsDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get([FromQuery] GetOrganizationsQuery query, [FromServices] GetOrganizationsQueryHandler handler, CancellationToken ct) =>
        Ok(await handler.Handle(query, ct));

    /// <summary>
    /// Компания по названию: досье (profile = null — не собрано) и свои вакансии. suggestionsHtml — разметка Google, показывать только в изолированном фрейме.
    /// </summary>
    [HttpGet("profile")]
    [ProducesResponseType(typeof(OrganizationDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetProfile([FromQuery] GetOrganizationQuery query, [FromServices] GetOrganizationQueryHandler handler, CancellationToken ct) =>
        Ok(await handler.Handle(query, ct));

    /// <summary>
    /// Собрать или обновить досье по открытым страницам компании. Ждёт ответа до нескольких минут, тратит один запрос дневного лимита.
    /// </summary>
    /// <response code="409">Досье об этой компании уже собирается.</response>
    /// <response code="503">Поиск не настроен, исчерпан лимит, провайдер не ответил источники не открылись или ответ не принят.</response>
    [HttpPost("research")]
    [ProducesResponseType(typeof(OrganizationProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(LlmUnavailableError), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Research([FromBody] ResearchOrganizationCommand command, [FromServices] ResearchOrganizationCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(command, ct)).Value);

    /// <summary>
    /// Удалить досье.
    /// </summary>
    /// <response code="404">Досье нет.</response>
    [HttpDelete("profile")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete([FromQuery] DeleteOrganizationProfileCommand command, [FromServices] DeleteOrganizationProfileCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(command, ct)).Value);
}
