namespace HhAutoApplier.Domain.Dialogs;

// Сообщение переписки в чате отклика hh.ru — работодателя или соискателя (#187). Не меняется после записи.
// EmployerMessage хранит только последнее сообщение работодателя с разбором, здесь — весь известный диалог:
// по нему LLM видит, о чём уже говорили
public class ChatMessage
{
    // Для EF
    private ChatMessage()
    {
    }

    public long Id { get; private set; }

    public Guid UserId { get; private set; }

    // Чат hh.ru (chatik)
    public long ChatId { get; private set; }

    // Номер сообщения на hh.ru
    public long MessageId { get; private set; }

    // false — написал сам соискатель
    public bool FromEmployer { get; private set; }

    public string Text { get; private set; } = "";

    public DateTimeOffset At { get; private set; }

    public static ChatMessage Create(Guid userId, long chatId, long messageId, bool fromEmployer, string text, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new DomainException("Пустое сообщение чата");

        text = text.Trim();
        return new ChatMessage
        {
            UserId = userId,
            ChatId = chatId,
            MessageId = messageId,
            FromEmployer = fromEmployer,
            Text = text.Length > EmployerMessage.MaxText ? text[..EmployerMessage.MaxText] : text,
            // Npgsql пишет в timestamptz только UTC
            At = at.ToUniversalTime(),
        };
    }
}
