using HhAutoApplier.Application.Commands.Notifications;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Queries.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace HhAutoApplier.Api.Controllers;

[Tags("Уведомления")]
[Route("api/notifications/settings")]
public class NotificationsController : ApiController
{
    /// <summary>
    /// Свои настройки уведомлений (#240): по каждому событию — Telegram и пуш браузера (Off, Silent, Sound), тихие часы по Москве.
    /// </summary>
    /// <response code="403">Вход по токену.</response>
    [HttpGet]
    [ProducesResponseType(typeof(NotificationSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ForbiddenError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Get([FromServices] GetNotificationSettingsQueryHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new GetNotificationSettingsQuery(), ct)).Value);

    /// <summary>
    /// Сохранить настройки. События не из списка не меняются; тихие часы заменяются (null — выключить).
    /// </summary>
    /// <response code="400">Неизвестное событие или режим, неверное время, указана одна граница тихих часов.</response>
    /// <response code="403">Вход по токену.</response>
    [HttpPut]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ValidationError), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ForbiddenError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Save(SaveNotificationSettingsCommand command,
        [FromServices] SaveNotificationSettingsCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(command, ct)).Value);
}
