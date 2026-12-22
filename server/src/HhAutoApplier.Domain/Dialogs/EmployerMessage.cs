using System.Text.RegularExpressions;

namespace HhAutoApplier.Domain.Dialogs;

// Что написал работодатель: отказ — по состоянию отклика hh.ru, без LLM; остальное разбирает LLM
public enum DialogKind
{
    Rejection = 0,
    Invitation = 1,
    Question = 2,
    Other = 3,
}

// Автоответ на отказ (решение владельца 2026-10-26): короткое «спасибо» отправляет расширение, где чат это позволяет
public enum AutoReplyState
{
    // Не нужен: не отказ, старый отказ с первого сбора или пользователь уже ответил сам
    None = 0,
    // Ждёт отправки расширением
    Pending = 1,
    Sent = 2,
    // Написать в чат нельзя (работодатель закрыл переписку) или отправка не удалась
    Unavailable = 3,
}

// Ответ, который подтвердил пользователь (#48, решение владельца 2026-12-22): вводит и отправляет в чат расширение
public enum ReplyState
{
    None = 0,
    // Подтверждён, ждёт расширения; ещё можно отменить
    Approved = 1,
    // Расширение забрало текст и отправляет; итог ещё не известен
    Sending = 2,
    Sent = 3,
    // Не отправлен или итог неизвестен — причина в ReplyError; нужно решение пользователя
    Failed = 4,
}

// Агрегат: последнее сообщение работодателя в чате отклика hh.ru (#26) с разбором и черновиком ответа.
// Одна запись на чат пользователя; новое сообщение работодателя заменяет прежнее и сбрасывает разбор.
// Отвечает работодателю человек: текст уходит в чат только после его подтверждения; исключение — автоответ на отказ
public partial class EmployerMessage
{
    // Для EF
    private EmployerMessage()
    {
    }

    public long Id { get; private set; }

    public Guid UserId { get; private set; }

    // Чат hh.ru (chatik)
    public long ChatId { get; private set; }

    // Вакансия чата; null — чат без вакансии
    public string? VacancyId { get; private set; }

    public string Title { get; private set; } = "";

    public string Company { get; private set; } = "";

    public long MessageId { get; private set; }

    public string Text { get; private set; } = "";

    public DateTimeOffset At { get; private set; }

    // Состояние отклика на hh.ru: DISCARD, INVITATION, INTERVIEW, RESPONSE…; null — не сообщено
    public string? HhState { get; private set; }

    public DateTimeOffset ReceivedAt { get; private set; }

    // Когда в этом чате отказали впервые, если после отказа работодатель написал ещё (#91): разбор хранится только
    // у последнего сообщения. null — отказа не было или отказ и есть последнее сообщение
    public DateTimeOffset? RejectedAt { get; private set; }

    // null — ждёт разбора LLM
    public DialogKind? Kind { get; private set; }

    public string? Summary { get; private set; }

    // Черновик ответа от LLM; отправляет человек
    public string? SuggestedReply { get; private set; }

    public string? LlmModel { get; private set; }

    public DateTimeOffset? AnalyzedAt { get; private set; }

    // Пользователь ответил или отметил «обработано»
    public DateTimeOffset? HandledAt { get; private set; }

    public AutoReplyState AutoReply { get; private set; }

    public DateTimeOffset? AutoReplyAt { get; private set; }

    public string? AutoReplyError { get; private set; }

    // Текст подтверждённого ответа — ровно он уходит работодателю
    public string? Reply { get; private set; }

    public ReplyState ReplyState { get; private set; }

    // Когда состояние ответа менялось последний раз
    public DateTimeOffset? ReplyAt { get; private set; }

    public string? ReplyError { get; private set; }

    public List<EmployerLink> ExternalLinks { get; private set; } = [];

    public bool AwaitsAnalysis => Kind is null;

    public bool IsRejection => HhState == Rejected;

    // Состояние hh.ru: работодатель отказал
    public const string Rejected = "DISCARD";

    // Состояния hh.ru: приглашение и собеседование — разные статусы отклика (#122)
    public const string Invitation = "INVITATION";

    public const string Interview = "INTERVIEW";

    // autoReply — отвечать ли на отказ автоматически (false — первый сбор: старые отказы без ответа)
    public static EmployerMessage Create(Guid userId, long chatId, string? vacancyId, string title, string company,
        long messageId, string text, DateTimeOffset at, string? hhState, DateTimeOffset receivedAt, bool autoReply)
    {
        var message = new EmployerMessage { UserId = userId, ChatId = chatId, ReceivedAt = receivedAt };
        message.Receive(vacancyId, title, company, messageId, text, at, hhState, receivedAt, autoReply);
        return message;
    }

    // Сообщение из сбора. Возвращает false, если это уже известное сообщение (меняются только карточка и состояние)
    public bool Receive(string? vacancyId, string title, string company, long messageId, string text, DateTimeOffset at,
        string? hhState, DateTimeOffset receivedAt, bool autoReply)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("Пустое сообщение работодателя");

        var wasRejection = IsRejection || Kind == DialogKind.Rejection;
        (VacancyId, Title, Company, HhState) = (vacancyId, Cut(title.Trim(), MaxTitle), Cut(company.Trim(), MaxTitle), hhState);
        if (messageId == MessageId)
            return false;

        if (wasRejection)
            RejectedAt ??= At;

        // hh.ru отдаёт время с поясом (+03:00), а Npgsql пишет в timestamptz только UTC
        (MessageId, Text, At, ReceivedAt) = (messageId, Cut(text.Trim(), MaxText), at.ToUniversalTime(), receivedAt);
        (Summary, SuggestedReply, LlmModel, AnalyzedAt, HandledAt) = (null, null, null, null, null);
        (AutoReply, AutoReplyAt, AutoReplyError) = (AutoReplyState.None, null, null);
        // Подтверждали ответ на прежнее сообщение: на новое он может не подходить — текст остаётся, решает пользователь
        if (ReplyState == ReplyState.Approved && !IsRejection)
            SetReply(ReplyState.Failed, receivedAt, "работодатель написал ещё до отправки — проверьте ответ и подтвердите снова");
        else
            (Reply, ReplyState, ReplyAt, ReplyError) = (null, ReplyState.None, null, null);

        if (IsRejection)
        {
            // Отказ понятен по состоянию: LLM не нужна, отвечать по существу нечего
            (Kind, AnalyzedAt) = (DialogKind.Rejection, receivedAt);
            if (autoReply)
                AutoReply = AutoReplyState.Pending;
        }
        else
        {
            Kind = null;
        }

        return true;
    }

    public void ApplyAnalysis(DialogKind kind, string summary, string? reply, string model, DateTimeOffset at)
    {
        if (!AwaitsAnalysis)
            throw new DomainException("Сообщение уже разобрано");

        Kind = kind;
        Summary = Cut(summary.Trim(), MaxSummary);
        SuggestedReply = string.IsNullOrWhiteSpace(reply) ? null : Cut(reply.Trim(), MaxText);
        (LlmModel, AnalyzedAt) = (model, at);
    }

    // Последнее сообщение в чате — от пользователя: он ответил сам, автоответ больше не нужен.
    // Совпало с подтверждённым ответом — он дошёл, даже если итог от расширения потерялся
    public void UserReplied(string text, DateTimeOffset at)
    {
        HandledAt ??= at;
        if (AutoReply == AutoReplyState.Pending)
            AutoReply = AutoReplyState.None;

        if (ReplyState is ReplyState.None or ReplyState.Sent)
            return;
        if (Words(text) == Words(Cut(Reply ?? "", MaxText)))
            SetReply(ReplyState.Sent, at);
        else if (ReplyState != ReplyState.Sending)
            (Reply, ReplyState, ReplyAt, ReplyError) = (null, ReplyState.None, at, null);
    }

    // «Обработано»: решил не отвечать — неотправленное подтверждение снимается
    public void MarkHandled(DateTimeOffset at)
    {
        HandledAt ??= at;
        if (ReplyState == ReplyState.Approved)
            SetReply(ReplyState.None, at);
    }

    // Пользователь подтвердил текст ответа. Зависшую отправку можно подтвердить снова не сразу: расширение могло ещё не закончить
    public void ApproveReply(string text, DateTimeOffset at)
    {
        text = text.Trim().Replace("\r\n", "\n");
        if (text.Length == 0)
            throw new DomainException("Ответ пустой");
        if (text.Length > MaxText)
            throw new DomainException($"Ответ длиннее {MaxText} символов");
        if (Placeholder().Match(text) is { Success: true } stub)
            throw new DomainException($"В ответе осталась заглушка {stub.Value} — замените её");
        if (ReplyState == ReplyState.Sent)
            throw new DomainException("Ответ на это сообщение уже отправлен");
        if (ReplyState == ReplyState.Sending && at - ReplyAt < SendingTimeout)
            throw new DomainException("Ответ как раз отправляется");

        Reply = text;
        HandledAt = null;
        SetReply(ReplyState.Approved, at);
    }

    // Передумал до отправки; текст остаётся в карточке
    public void CancelReply(DateTimeOffset at)
    {
        if (ReplyState != ReplyState.Approved)
            throw new DomainException(ReplyState is ReplyState.Sending or ReplyState.Sent ? "Поздно: ответ уже отправляется или отправлен" : "Ответ не ждёт отправки");
        SetReply(ReplyState.None, at);
    }

    // Расширение забирает текст перед самым вводом в чат. Забрать можно один раз: второй браузер того же ответа не отправит
    public string ClaimReply(DateTimeOffset at)
    {
        if (ReplyState != ReplyState.Approved || Reply is null)
            throw new DomainException($"Ответ не ждёт отправки, сейчас {ReplyState}");
        SetReply(ReplyState.Sending, at);
        return Reply;
    }

    // Итог от расширения. Отчёт мог прийти повторно или после того, как ответ уже нашёлся в чате, — тогда Sent остаётся
    public void ReportReply(bool sent, string? error, DateTimeOffset at)
    {
        if (ReplyState == ReplyState.Sent)
            return;
        if (ReplyState != ReplyState.Sending && (sent || ReplyState != ReplyState.Approved))
            throw new DomainException($"Ответ не отправляется, сейчас {ReplyState}");

        SetReply(sent ? ReplyState.Sent : ReplyState.Failed, at,
            sent ? null : string.IsNullOrWhiteSpace(error) ? "не отправлен" : Cut(error.Trim(), 500));
        if (sent)
            HandledAt ??= at;
    }

    private void SetReply(ReplyState state, DateTimeOffset at, string? error = null) => (ReplyState, ReplyAt, ReplyError) = (state, at, error);

    // LLM оставляет [удобное время] там, где нужен ответ человека: работодателю такое не уходит
    [GeneratedRegex(@"\[[^\[\]\n]+\]")]
    private static partial Regex Placeholder();

    public static bool HasPlaceholder(string text) => Placeholder().IsMatch(text);

    private static string Words(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public int RecordExternalLinks(DateTimeOffset now)
    {
        if (IsRejection)
            return 0;
        var count = ExternalLinks.Count;
        var known = ExternalLinks.Select(link => link.Url).ToHashSet(StringComparer.Ordinal);
        ExternalLinks.AddRange(EmployerLink.Extract(Text, MessageId, now).Where(link => known.Add(link.Url)).Take(12));
        return ExternalLinks.Count - count;
    }

    // Итог автоответа от расширения; error — почему не отправлено
    public void ReportAutoReply(bool sent, string? error, DateTimeOffset at)
    {
        if (AutoReply != AutoReplyState.Pending)
            throw new DomainException($"Автоответ не ждёт отправки, сейчас {AutoReply}");

        AutoReply = sent ? AutoReplyState.Sent : AutoReplyState.Unavailable;
        AutoReplyAt = at;
        AutoReplyError = sent || string.IsNullOrWhiteSpace(error) ? null : Cut(error.Trim(), 500);
        if (sent)
            HandledAt ??= at;
    }

    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    public const int MaxText = 4000;

    public static readonly TimeSpan SendingTimeout = TimeSpan.FromMinutes(10);

    public const int MaxTitle = 300;

    public const int MaxSummary = 1000;
}
