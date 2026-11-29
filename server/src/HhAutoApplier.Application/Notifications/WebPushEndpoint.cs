using System.Security.Cryptography;
using System.Text;

namespace HhAutoApplier.Application.Notifications;

public static class WebPushEndpoint
{
    public static Uri? Parse(string? value)
    {
        if (value is null || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0
            || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || !uri.IdnHost.Equals("fcm.googleapis.com", StringComparison.OrdinalIgnoreCase))
            return null;

        return uri.AbsolutePath.StartsWith("/fcm/send/", StringComparison.Ordinal) && uri.AbsolutePath.Length > "/fcm/send/".Length
            ? uri : null;
    }

    public static bool IsKey(string? value, int size, byte? prefix = null)
    {
        if (value is null || value.Any(ch => !(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')))
            return false;
        try
        {
            var padded = value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '=');
            var bytes = Convert.FromBase64String(padded);
            return bytes.Length == size && (prefix is null || bytes[0] == prefix)
                && Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_') == value;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string Fingerprint(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
