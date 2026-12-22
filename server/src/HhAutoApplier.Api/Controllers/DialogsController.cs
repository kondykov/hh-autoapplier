using System.ComponentModel.DataAnnotations;
using HhAutoApplier.Application.Commands.Dialogs;
using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using HhAutoApplier.Application.Queries.Dialogs;
using HhAutoApplier.Domain.Dialogs;
using Microsoft.AspNetCore.Mvc;

namespace HhAutoApplier.Api.Controllers;

[Tags("Диалоги")]
[Route("api/dialogs")]
public class DialogsController : ApiController
{
    [HttpGet("external-links")]
    public async Task<IActionResult> GetExternalLinks([FromQuery] GetEmployerLinksQuery query,
        [FromServices] GetEmployerLinksQueryHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(query, ct)).Value);

    [HttpPost("{chatId:long}/external-links/{key}")]
    public async Task<IActionResult> DecideExternalLink(long chatId, string key, [FromBody] EmployerLinkRequest request,
        [FromServices] DecideEmployerLinkCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new DecideEmployerLinkCommand(chatId, key, request.Decision), ct)).Value);

    /// <summary>
    /// Сообщения работодателей с разбором LLM, новые сверху; handled=false — необработанные. Страница — веб-интерфейс, «Ответы работодателей» (/dialogs).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<EmployerMessageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ForbiddenError), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Get(
        [FromQuery] GetDialogsQuery query,
        [FromServices] GetDialogsQueryHandler handler,
        CancellationToken ct
    )
    {
        return FromResult((await handler.Handle(query, ct)).Value);
    }

    /// <summary>
    /// Чаты откликов от расширения: последнее сообщение и состояние отклика hh.ru. Отказ → Rejected, приглашение → Invited, собеседование → Interview;
    /// сообщения работодателей (кроме отказов) разбирает LLM в фоне. В ответе — чаты, где ждёт автоответ на отказ.
    /// </summary>
    /// <response code="409">Запрос без пользователя, или те же чаты одновременно записал другой запрос.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ImportDialogsResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Import(
        [FromBody] ImportDialogsCommand command,
        [FromServices] ImportDialogsCommandHandler handler,
        CancellationToken ct
    )
    {
        return FromResult((await handler.Handle(command, ct)).Value);
    }

    /// <summary>
    /// Сообщение обработано: пользователь ответил сам или решил не отвечать.
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    [HttpPost("{chatId:long}/handled")]
    [ProducesResponseType(typeof(EmployerMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkHandled(
        long chatId,
        [FromServices] MarkDialogHandledCommandHandler handler,
        CancellationToken ct
    )
    {
        return FromResult((await handler.Handle(new MarkDialogHandledCommand(chatId), ct)).Value);
    }

    /// <summary>
    /// Итог автоответа на отказ от расширения: sent = false — написать нельзя, error — почему.
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    /// <response code="409">Автоответ не ждёт отправки.</response>
    [HttpPost("{chatId:long}/auto-reply")]
    [ProducesResponseType(typeof(EmployerMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReportAutoReply(
        long chatId,
        [FromBody] AutoReplyRequest request,
        [FromServices] ReportAutoReplyCommandHandler handler,
        CancellationToken ct
    )
    {
        var command = new ReportAutoReplyCommand { ChatId = chatId, MessageId = request.MessageId, Sent = request.Sent, Error = request.Error };
        return FromResult((await handler.Handle(command, ct)).Value);
    }

    /// <summary>
    /// Подтвердить ответ работодателю: этот текст расширение само введёт в чат hh.ru и отправит. messageId — сообщение, на которое отвечают.
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    /// <response code="409">Работодатель написал новое сообщение, в тексте осталась [заглушка] или ответ уже отправлен.</response>
    [HttpPost("{chatId:long}/reply")]
    [ProducesResponseType(typeof(EmployerMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ApproveReply(long chatId, [FromBody] ApproveReplyRequest request,
        [FromServices] ApproveReplyCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new ApproveReplyCommand(chatId, request.MessageId, request.Text), ct)).Value);

    /// <summary>
    /// Отменить подтверждённый ответ, пока расширение его не забрало.
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    /// <response code="409">Ответ уже отправляется, отправлен или не подтверждён.</response>
    [HttpPost("{chatId:long}/reply/cancel")]
    [ProducesResponseType(typeof(EmployerMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelReply(long chatId, [FromServices] CancelReplyCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new CancelReplyCommand(chatId), ct)).Value);

    /// <summary>
    /// Подтверждённые ответы, которые ждут отправки расширением, без текста.
    /// </summary>
    [HttpGet("replies")]
    [ProducesResponseType(typeof(IReadOnlyList<PendingReplyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPendingReplies([FromServices] GetPendingRepliesQueryHandler handler, CancellationToken ct) =>
        Ok(await handler.Handle(new GetPendingRepliesQuery(), ct));

    /// <summary>
    /// Забрать текст ответа перед вводом в чат: отдаётся один раз, после этого ответ — «отправляется».
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    /// <response code="409">Ответ отменён, уже забран или в чате новое сообщение.</response>
    [HttpPost("{chatId:long}/reply/claim")]
    [ProducesResponseType(typeof(ClaimedReplyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ClaimReply(long chatId, [FromBody] ClaimReplyRequest request,
        [FromServices] ClaimReplyCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new ClaimReplyCommand(chatId, request.MessageId), ct)).Value);

    /// <summary>
    /// Итог отправки ответа от расширения: sent = false — не отправлен, error — почему.
    /// </summary>
    /// <response code="404">Чат не найден.</response>
    /// <response code="409">Ответ не отправлялся или в чате новое сообщение.</response>
    [HttpPost("{chatId:long}/reply/report")]
    [ProducesResponseType(typeof(EmployerMessageDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(NotFoundError), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ConflictError), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReportReply(long chatId, [FromBody] ReportReplyRequest request,
        [FromServices] ReportReplyCommandHandler handler, CancellationToken ct) =>
        FromResult((await handler.Handle(new ReportReplyCommand(chatId, request.MessageId, request.Sent, request.Error), ct)).Value);
}

public record ApproveReplyRequest(long MessageId, [Required][MaxLength(EmployerMessage.MaxText)] string Text);

public record ClaimReplyRequest(long MessageId);

public record ReportReplyRequest(long MessageId, bool Sent, [MaxLength(500)] string? Error);

public record AutoReplyRequest(bool Sent, [MaxLength(500)] string? Error, long? MessageId = null);

public record EmployerLinkRequest(EmployerLinkDecision Decision);
