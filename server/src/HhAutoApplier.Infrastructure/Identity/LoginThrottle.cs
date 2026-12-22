using System.Net;
using System.Net.Sockets;

namespace HhAutoApplier.Infrastructure.Identity;

/// <summary>
/// Неудачные входы считаются по паре «email + адрес клиента» (#173): счётчик на учётной записи позволял бы любому, кто знает
/// email, держать чужой вход закрытым. Попытка занимает место до проверки пароля, поэтому параллельные запросы лимит не обходят;
/// верный пароль счётчик снимает. Неизвестный email считается так же — по ответу не понять, заведён ли он.
/// Состояние — в памяти: перезапуск API его сбрасывает.
/// </summary>
public class LoginThrottle(TimeProvider clock)
{
    public const int MaxFailures = 5;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    // Сколько пар помнить, прежде чем вычищать истёкшие
    private const int MaxEntries = 10_000;

    private readonly Lock _lock = new();

    private readonly Dictionary<(string Email, string Address), (int Count, DateTimeOffset Until)> _attempts = [];

    /// <summary>Занять попытку; false — вход с этого адреса в эту учётную запись временно закрыт.</summary>
    public bool TryBegin(string email, IPAddress? address)
    {
        var key = Key(email, address);
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            if (_attempts.Count >= MaxEntries)
                foreach (var expired in _attempts.Where(a => a.Value.Until <= now).Select(a => a.Key).ToList())
                    _attempts.Remove(expired);

            var count = _attempts.TryGetValue(key, out var entry) && entry.Until > now ? entry.Count : 0;
            if (count >= MaxFailures)
                return false;

            // Срок — от последней попытки; отказ его не продлевает
            _attempts[key] = (count + 1, now + Window);
            return true;
        }
    }

    public void Succeeded(string email, IPAddress? address)
    {
        lock (_lock)
            _attempts.Remove(Key(email, address));
    }

    /// <summary>Снять ограничение с учётной записи на всех адресах: администратор сбросил пароль.</summary>
    public void Forget(string email)
    {
        var normalized = email.ToUpperInvariant();
        lock (_lock)
            foreach (var key in _attempts.Keys.Where(k => k.Email == normalized).ToList())
                _attempts.Remove(key);
    }

    public void Clear()
    {
        lock (_lock)
            _attempts.Clear();
    }

    /// <summary>Клиент по адресу: у IPv6 — сеть /64, её целиком получает один абонент.</summary>
    public static string ClientKey(IPAddress? address)
    {
        if (address is null)
            return "unknown";

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }

    private static (string, string) Key(string email, IPAddress? address) => (email.ToUpperInvariant(), ClientKey(address));
}
