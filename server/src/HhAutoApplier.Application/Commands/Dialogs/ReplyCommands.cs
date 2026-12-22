using HhAutoApplier.Application.Dtos;
using HhAutoApplier.Application.Errors;
using OneOf;

namespace HhAutoApplier.Application.Commands.Dialogs;

// Подтверждённый ответ работодателю (#48): подтвердить или отменить — пользователь (веб, Telegram); забрать текст и сообщить итог — расширение.
// MessageId — сообщение работодателя, на которое отвечают: пришло новое — прежнее подтверждение не действует

public record ApproveReplyCommand(long ChatId, long MessageId, string Text);

public record CancelReplyCommand(long ChatId);

public record ClaimReplyCommand(long ChatId, long MessageId);

public record ReportReplyCommand(long ChatId, long MessageId, bool Sent, string? Error);

// На .NET 11: public union ChangeReplyResult(EmployerMessageDto, NotFoundError, ConflictError);
[GenerateOneOf]
public partial class ChangeReplyResult : OneOfBase<EmployerMessageDto, NotFoundError, ConflictError>;

// На .NET 11: public union ClaimReplyResult(ClaimedReplyDto, NotFoundError, ConflictError);
[GenerateOneOf]
public partial class ClaimReplyResult : OneOfBase<ClaimedReplyDto, NotFoundError, ConflictError>;
