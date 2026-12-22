using System.Linq.Expressions;
using HhAutoApplier.Domain.Dialogs;

namespace HhAutoApplier.Application.Dtos;

// Чат, где ждёт автоответ на отказ: расширение отправляет свой шаблон и сообщает итог
public record AutoReplyDto(long ChatId, string? VacancyId, string Title, string Company, long MessageId);

// Итог приёма чатов: сколько новых сообщений работодателей, сколько откликов стали отказами, приглашениями и собеседованиями,
// сколько потерянных откликов найдено по чатам (Recovered → Applied). Interviews — новое поле (#122), контракт не меняет
public record ImportDialogsResultDto(int Received, int NewMessages, int Rejected, int Invited, int Recovered, IReadOnlyList<AutoReplyDto> AutoReplies,
    int Interviews = 0, int ExternalLinks = 0);

// Подтверждённый ответ, который ждёт расширения. Текста здесь нет: его отдаёт только «забрать» (claim) — один раз
public record PendingReplyDto(long ChatId, long MessageId, string Title, string Company);

public record ClaimedReplyDto(long ChatId, long MessageId, string Text);

public record DialogsAnalysisResultDto(int Analyzed, int Failed, int Remaining, string? StoppedBy);

public record EmployerMessageDto
{
    public long ChatId { get; init; }

    public string? VacancyId { get; init; }

    // Сообщение, на которое отвечают: подтверждение ответа действует только на него
    public long MessageId { get; init; }

    public string Title { get; init; } = "";

    public string Company { get; init; } = "";

    public string Text { get; init; } = "";

    public DateTimeOffset At { get; init; }

    public string? HhState { get; init; }

    public DialogKind? Kind { get; init; }

    public string? Summary { get; init; }

    public string? SuggestedReply { get; init; }

    public string? LlmModel { get; init; }

    public DateTimeOffset? HandledAt { get; init; }

    public AutoReplyState AutoReply { get; init; }

    public string? AutoReplyError { get; init; }

    // Подтверждённый ответ (#48) и что с ним
    public string? Reply { get; init; }

    public ReplyState ReplyState { get; init; }

    public DateTimeOffset? ReplyAt { get; init; }

    public string? ReplyError { get; init; }

    public static Expression<Func<EmployerMessage, EmployerMessageDto>> Projection { get; } = source => new EmployerMessageDto
    {
        ChatId = source.ChatId,
        VacancyId = source.VacancyId,
        MessageId = source.MessageId,
        Title = source.Title,
        Company = source.Company,
        Text = source.Text,
        At = source.At,
        HhState = source.HhState,
        Kind = source.Kind,
        Summary = source.Summary,
        SuggestedReply = source.SuggestedReply,
        LlmModel = source.LlmModel,
        HandledAt = source.HandledAt,
        AutoReply = source.AutoReply,
        AutoReplyError = source.AutoReplyError,
        Reply = source.Reply,
        ReplyState = source.ReplyState,
        ReplyAt = source.ReplyAt,
        ReplyError = source.ReplyError,
    };

    private static readonly Func<EmployerMessage, EmployerMessageDto> Map = Projection.Compile();

    public static EmployerMessageDto From(EmployerMessage source) => Map(source);
}
