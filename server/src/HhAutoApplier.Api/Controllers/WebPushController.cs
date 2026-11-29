using HhAutoApplier.Application.Commands.Notifications;
using HhAutoApplier.Application.Queries.Notifications;
using Microsoft.AspNetCore.Mvc;

namespace HhAutoApplier.Api.Controllers;

[Tags("Web Push")]
[Route("api/web-push")]
public class WebPushController : ApiController
{
    [HttpGet]
    public async Task<WebPushSettingsDto> Get([FromServices] GetWebPushQueryHandler handler, CancellationToken ct) =>
        await handler.Handle(new GetWebPushQuery(), ct);

    [HttpPut("devices")]
    public async Task<IActionResult> Set(SetWebPushCommand command, [FromServices] SetWebPushCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(command, ct)).Value);

    [HttpDelete("devices/{id:guid}")]
    public async Task<IActionResult> Disable(Guid id, [FromServices] DisableWebPushCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new DisableWebPushCommand(id), ct)).Value);
}
