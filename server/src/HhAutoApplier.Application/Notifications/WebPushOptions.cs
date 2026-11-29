namespace HhAutoApplier.Application.Notifications;

public sealed class WebPushOptions
{
    public const string Section = "WebPush";

    public string PublicKey { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string Subject { get; set; } = "";
    public bool Configured => WebPushEndpoint.IsKey(PublicKey, 65, 4)
        && WebPushEndpoint.IsKey(PrivateKey, 32)
        && Uri.TryCreate(Subject, UriKind.Absolute, out var subject)
        && subject.Scheme is "https" or "mailto";
}
