using HhAutoApplier.Domain.Notifications;

namespace HhAutoApplier.Application.Notifications;

public sealed record WebPushContent(string Title, string Body, string Path)
{
    public static WebPushContent? For(NotificationKind kind) => kind switch
    {
        NotificationKind.Review => new("Нужна проверка", "Есть отклики на ручной проверке.", "/review"),
        NotificationKind.EmployerReply => new("Ответ работодателя", "Пришло приглашение или вопрос.", "/dialogs"),
        NotificationKind.ExternalLink => new("Внешняя анкета или тест", "Работодатель прислал ссылку на следующий шаг.", "/dialogs?tab=external"),
        NotificationKind.Captcha => new("Очередь остановлена", "На hh.ru появилась капча.", "/vacancies?status=Queued"),
        NotificationKind.SignedOut => new("Очередь остановлена", "Нужно войти в hh.ru.", "/vacancies?status=Queued"),
        _ => null,
    };
}
