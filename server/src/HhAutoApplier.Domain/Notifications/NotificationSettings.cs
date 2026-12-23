namespace HhAutoApplier.Domain.Notifications;

public enum NotificationMode
{
    // Не присылать
    Off = 0,
    // Присылать без звука
    Silent = 1,
    // Присылать со звуком
    Sound = 2,
}

public class NotificationRule
{
    public NotificationKind Kind { get; init; }

    public NotificationMode Telegram { get; init; }

    public NotificationMode Push { get; init; }
}

// Агрегат: какие события и как присылать пользователю (#240) — один на пользователя. Событие без правила идёт по умолчанию,
// поэтому новый вид уведомления работает и у тех, кто настройки уже сохранил
public class NotificationSettings
{
    // Виды, которые настраиваются. Сводка пропущенного (MissedDigest) собирается из них и своего правила не имеет
    public static readonly IReadOnlyList<NotificationKind> Kinds =
    [
        NotificationKind.EmployerReply, NotificationKind.ExternalLink, NotificationKind.Review, NotificationKind.Questionnaire,
        NotificationKind.Captcha, NotificationKind.SignedOut, NotificationKind.DailyLimit,
        NotificationKind.LlmUnavailable, NotificationKind.LlmQuality, NotificationKind.SourceBlocked,
    ];

    // Для EF
    private NotificationSettings()
    {
    }

    public Guid UserId { get; private set; }

    public List<NotificationRule> Rules { get; private set; } = [];

    // Тихие часы по Москве: всё приходит, но без звука. Обе границы или ни одной; From включительно, To — нет
    public TimeOnly? QuietFrom { get; private set; }

    public TimeOnly? QuietTo { get; private set; }

    public static NotificationSettings Create(Guid userId) => new() { UserId = userId };

    // Виды, которых нет в списке, остаются как были. Список пересобирается, чтобы EF видел изменение JSON-колонки
    public void Change(IReadOnlyCollection<NotificationRule> rules, TimeOnly? quietFrom, TimeOnly? quietTo)
    {
        if (rules.FirstOrDefault(r => !Kinds.Contains(r.Kind)) is { } unknown)
            throw new DomainException($"Уведомление {unknown.Kind} не настраивается");
        if (rules.Any(r => !Enum.IsDefined(r.Telegram) || !Enum.IsDefined(r.Push)))
            throw new DomainException("Неизвестный режим уведомления");
        if (rules.DistinctBy(r => r.Kind).Count() != rules.Count)
            throw new DomainException("Уведомление указано дважды");
        if (quietFrom is null != quietTo is null)
            throw new DomainException("Укажите и начало, и конец тихих часов");
        if (quietFrom is not null && quietFrom == quietTo)
            throw new DomainException("Начало и конец тихих часов совпадают");

        Rules = [.. Rules.Where(old => rules.All(r => r.Kind != old.Kind)), .. rules];
        (QuietFrom, QuietTo) = (quietFrom, quietTo);
    }

    public NotificationMode Telegram(NotificationKind kind) => kind == NotificationKind.MissedDigest
        // Сводка пропущенного — из откликов на проверке и анкет: звук, если он есть хотя бы у одного
        ? (NotificationMode)Math.Max((int)Telegram(NotificationKind.Review), (int)Telegram(NotificationKind.Questionnaire))
        : Rule(kind)?.Telegram ?? NotificationMode.Sound;

    public NotificationMode Push(NotificationKind kind) => Rule(kind)?.Push ?? (kind switch
    {
        NotificationKind.Review or NotificationKind.EmployerReply or NotificationKind.ExternalLink
            or NotificationKind.Captcha or NotificationKind.SignedOut => NotificationMode.Sound,
        _ => NotificationMode.Off,
    });

    public bool IsQuiet(TimeOnly time) => QuietFrom is { } from && QuietTo is { } to
        && (from < to ? time >= from && time < to : time >= from || time < to);

    private NotificationRule? Rule(NotificationKind kind) => Rules.FirstOrDefault(r => r.Kind == kind);
}
