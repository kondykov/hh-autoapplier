namespace HhAutoApplier.Domain.Notifications;

public sealed class WebPushSubscription
{
    private WebPushSubscription() { }

    public WebPushSubscription(Guid userId, string endpoint, string publicKey, string authSecret)
    {
        Id = Guid.NewGuid();
        UserId = userId;
        Endpoint = endpoint;
        RefreshKeys(publicKey, authSecret);
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string Endpoint { get; private set; } = "";
    public string PublicKey { get; private set; } = "";
    public string AuthSecret { get; private set; } = "";

    public void RefreshKeys(string publicKey, string authSecret) =>
        (PublicKey, AuthSecret) = (publicKey, authSecret);
}
