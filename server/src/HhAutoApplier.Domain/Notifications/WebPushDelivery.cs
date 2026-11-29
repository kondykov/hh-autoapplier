namespace HhAutoApplier.Domain.Notifications;

public sealed class WebPushDelivery
{
    private WebPushDelivery() { }

    public WebPushDelivery(Guid subscriptionId, DateTimeOffset at) =>
        (SubscriptionId, NextAttemptAt) = (subscriptionId, at);

    public long NotificationId { get; private set; }
    public Guid SubscriptionId { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }
    public int Attempts { get; private set; }
    public string? Error { get; private set; }

    public void MarkSent(DateTimeOffset at)
    {
        Attempts++;
        (SentAt, NextAttemptAt, Error) = (at, null, null);
    }

    public void Cancel(string reason) => (NextAttemptAt, Error) = (null, reason);

    public void MarkFailed(string reason, DateTimeOffset now, DateTimeOffset expiresAt, bool retry)
    {
        Attempts++;
        var next = now.AddMinutes(Math.Pow(2, Math.Min(Attempts - 1, 6)));
        (NextAttemptAt, Error) = (retry && next < expiresAt ? next : null, reason);
    }
}
